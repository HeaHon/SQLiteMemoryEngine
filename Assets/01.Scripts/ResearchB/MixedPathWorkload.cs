using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>Hot 또는 Cold 명령 한 건. 모든 엔진이 같은 입력을 재생한다 (계산된 변경 행·결과는 담지 않는다).</summary>
    public struct TraceCommand
    {
        public bool IsCold;
        public HotCommand Hot;
        public ColdCommand Cold;
        public int Tick;

        public static TraceCommand FromHot(HotOp op, int entityId = 0, int key = 0, int amount = 0, float x = 0, float y = 0, float x2 = 0, float y2 = 0) =>
            new TraceCommand { Hot = new HotCommand { Op = op, EntityId = entityId, Key = key, Amount = amount, X = x, Y = y, X2 = x2, Y2 = y2 } };

        public static TraceCommand FromCold(ColdCommand c) => new TraceCommand { IsCold = true, Cold = c };

        public string Name => IsCold ? Cold.Op.ToString() : Hot.Op.ToString();
    }

    public static class TraceRunner
    {
        public static void Run(HotPathSession s, in TraceCommand c, HotResult r)
        {
            if (c.IsCold) s.ExecuteCold(c.Cold, r); else s.Execute(c.Hot, null, r);
        }

        public static string Hash(IEnumerable<TraceCommand> commands)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                foreach (var c in commands)
                {
                    w.Write(c.Tick); w.Write(c.IsCold);
                    if (c.IsCold)
                    {
                        var k = c.Cold;
                        w.Write((int)k.Op); w.Write(k.Category); w.Write(k.EntityId); w.Write(k.A); w.Write(k.B); w.Write(k.C);
                        w.Write(BitConverter.SingleToInt32Bits(k.X)); w.Write(BitConverter.SingleToInt32Bits(k.Y)); w.Write(BitConverter.SingleToInt32Bits(k.Z)); w.Write(k.FailAfter); w.Write(k.Mode);
                    }
                    else
                    {
                        var k = c.Hot;
                        w.Write((int)k.Op); w.Write(k.Category); w.Write(k.EntityId); w.Write(k.Key); w.Write(k.Amount);
                        w.Write(BitConverter.SingleToInt32Bits(k.X)); w.Write(BitConverter.SingleToInt32Bits(k.Y)); w.Write(BitConverter.SingleToInt32Bits(k.X2)); w.Write(BitConverter.SingleToInt32Bits(k.Y2));
                    }
                }
                w.Flush();
                using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", "").ToLowerInvariant();
            }
        }
    }

    /// <summary>Mixed 프로파일 (인계서 §4). 틱당 명령 수·활성 Entity 수는 인자로 줄일 수 있다.</summary>
    public sealed class MixedProfile
    {
        public int Active = 64, CommandsPerTick = 100;
        public const double FrameBudgetMs = 1000.0 / 60.0;

        /// <summary>C1/C2/C3 100명령 구성: H03, 상태 조회(H01/H04 교대), HP·MP, H05, H06, H07, H09, C03/C04 교대.</summary>
        public int[] Counts(DataComplexity c)
        {
            int[] b = c == DataComplexity.C1_Low ? new[] { 41, 34, 21, 0, 0, 0, 4, 0 }
                    : c == DataComplexity.C2_Mid ? new[] { 32, 26, 16, 11, 10, 0, 3, 2 }
                    : new[] { 30, 25, 15, 10, 10, 5, 3, 2 };
            if (CommandsPerTick == 100) return b;
            // 인자로 틱당 명령 수를 바꾸면 같은 비율로 비례 배분하고 나머지는 첫 항목에 더한다.
            var r = b.Select(x => x * CommandsPerTick / 100).ToArray();
            r[0] += CommandsPerTick - r.Sum();
            return r;
        }
    }

    public sealed class MixedTrace
    {
        public TraceCommand[][] Ticks;
        public string Hash;
        public int Commands => Ticks.Sum(t => t.Length);
        public IEnumerable<TraceCommand> All => Ticks.SelectMany(t => t);
    }

    public static class MixedTraceGenerator
    {
        public const int StreamBase = 200;

        /// <summary>정렬된 실제 키 풀(상위 Active개 Entity)에서 SplitMix64(WorkloadSeed)로 틱을 만든다. 상태 변화(상태 만료, 새 InstanceId)는 입력 데이터로만 추적한다.</summary>
        public static MixedTrace Generate(CanonicalDataSet data, MixedProfile profile, int ticks, int stream)
        {
            var rt = data.Runtime;
            var rng = new SplitMix64(SplitMix64.StreamState(StreamBase + stream, HotWorkload.WorkloadSeed));
            var active = rt.Entities.Select(e => e.EntityId).OrderBy(x => x).Take(profile.Active).ToArray();
            var activeSet = new HashSet<int>(active);
            var transforms = rt.Transforms.Where(t => activeSet.Contains(t.EntityId)).ToDictionary(t => t.EntityId);
            var statusRemaining = rt.Statuses.Where(s => activeSet.Contains(s.EntityId)).OrderBy(s => s.InstanceId).ToDictionary(s => s.InstanceId, s => (Owner: s.EntityId, Remaining: s.RemainingTicks));
            var liveStatus = statusRemaining.Keys.OrderBy(x => x).ToList();
            var skills = rt.Skills.Where(s => activeSet.Contains(s.EntityId)).OrderBy(s => s.EntityId).ThenBy(s => s.SkillId).ToArray();
            int nextInventory = rt.World.NextInventoryInstanceId;
            int missingEntity = rt.World.NextEntityId + 1_000_000, missingInstance = rt.World.NextInventoryInstanceId + 1_000_000;
            var consumable = data.Master.ItemDefinitions.Where(d => d.ItemType == ItemType.Consumable).OrderBy(d => d.ItemId).Select(d => d.ItemId).FirstOrDefault();
            var counts = profile.Counts(data.Complexity);
            var pending = new List<(int Instance, int Quantity)>();
            var grantOwner = new Dictionary<int, int>(); // 예측한 새 InstanceId → 소유자
            int stateParity = 0, invParity = 0;
            var ticksOut = new TraceCommand[ticks][];

            for (int t = 0; t < ticks; t++)
            {
                var kinds = new List<int>(profile.CommandsPerTick);
                for (int k = 0; k < counts.Length; k++) for (int i = 0; i < counts[k]; i++) kinds.Add(k);
                for (int i = kinds.Count - 1; i > 0; i--) { int j = rng.NextInt(0, i + 1); (kinds[i], kinds[j]) = (kinds[j], kinds[i]); }

                var list = new TraceCommand[kinds.Count];
                for (int n = 0; n < kinds.Count; n++)
                {
                    int entity = rng.NextInt(0, 16) == 0 ? missingEntity : active[rng.NextInt(0, active.Length)];
                    TraceCommand c;
                    switch (kinds[n])
                    {
                        case 0: // H03
                            c = TraceCommand.FromHot(HotOp.H03, entity, 0, 0, rng.NextInt(-10000, 10001) / 16f, rng.NextInt(-10000, 10001) / 16f);
                            break;
                        case 1: // H01/H04 교대
                            c = TraceCommand.FromHot((stateParity++ & 1) == 0 ? HotOp.H01 : HotOp.H04, entity);
                            break;
                        case 2: // HP·MP
                            c = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.M01, EntityId = entity, A = rng.NextInt(1, 31), B = rng.NextInt(1, 11) });
                            break;
                        case 3: // H05
                            c = TraceCommand.FromHot(HotOp.H05, entity);
                            break;
                        case 4: // H06
                            if (liveStatus.Count > 0 && rng.NextInt(0, 16) != 0)
                            {
                                int at = rng.NextInt(0, liveStatus.Count);
                                int id = liveStatus[at]; var st = statusRemaining[id];
                                c = TraceCommand.FromHot(HotOp.H06, st.Owner, id);
                                if (st.Remaining <= 1) liveStatus.RemoveAt(at); else statusRemaining[id] = (st.Owner, st.Remaining - 1);
                            }
                            else c = TraceCommand.FromHot(HotOp.H06, entity, rt.World.NextStatusInstanceId + 1_000_000);
                            break;
                        case 5: // H07
                            if (skills.Length > 0 && rng.NextInt(0, 16) != 0) { var s = skills[rng.NextInt(0, skills.Length)]; c = TraceCommand.FromHot(HotOp.H07, s.EntityId, s.SkillId); }
                            else c = TraceCommand.FromHot(HotOp.H07, entity, 999_999);
                            break;
                        case 6: // H09
                        {
                            var tf = transforms[active[rng.NextInt(0, active.Length)]];
                            c = TraceCommand.FromHot(HotOp.H09, 0, tf.ZoneId, 0, tf.PosX - 128, tf.PosY - 128, tf.PosX + 128, tf.PosY + 128);
                            break;
                        }
                        default: // C03/C04 교대
                            if ((invParity++ & 1) == 0)
                            {
                                int q = rng.NextInt(1, 4), owner = active[rng.NextInt(0, active.Length)];
                                c = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C03, EntityId = owner, A = consumable, B = q });
                                grantOwner[nextInventory] = owner;
                                pending.Add((nextInventory++, q));
                            }
                            else if (pending.Count > 0)
                            {
                                var p = pending[0];
                                c = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C04, EntityId = grantOwner[p.Instance], A = p.Instance, B = 1 });
                                if (p.Quantity <= 1) pending.RemoveAt(0); else pending[0] = (p.Instance, p.Quantity - 1);
                            }
                            else c = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C04, EntityId = entity, A = missingInstance, B = 1 });
                            break;
                    }
                    c.Tick = t;
                    list[n] = c;
                }
                ticksOut[t] = list;
            }
            var trace = new MixedTrace { Ticks = ticksOut };
            trace.Hash = TraceRunner.Hash(trace.All);
            return trace;
        }
    }

    /// <summary>
    /// 연산별 정합성 시나리오(경계 포함)와 짧은 측정용 명령. 입력 Canonical에서 키를 골라 만들며 결정론적이다.
    /// 이후 명령은 앞선 명령이 만든 상태(새 InstanceId 등)를 쓰므로 모든 엔진이 같은 순서로 재생해야 한다.
    /// </summary>
    public sealed class ColdFixtureKeys
    {
        public int Owner, OtherOwner, EmptyOwner, MissingEntity, MissingInstance, Consumable, Weapon, Armor, NextInventory, NextEntity;
        public int DefinitionId, ZoneId;
        public int OtherInstance;     // OtherOwner의 인벤토리 항목
        public int StatusId, StatusMax;
        public int Party;
        public int QuestEntity, QuestId, QuestRequired, QuestEntity2, QuestId2, QuestRequired2, QuestMissing;
        public int HeavyEntity;       // 삭제용: 참조가 가장 많은 Entity

        public static ColdFixtureKeys Pick(CanonicalDataSet d)
        {
            var rt = d.Runtime; var m = d.Master;
            var k = new ColdFixtureKeys();
            var ids = rt.Entities.Select(e => e.EntityId).OrderBy(x => x).ToList();
            var invCount = rt.Inventory.GroupBy(i => i.OwnerId).ToDictionary(g => g.Key, g => g.Count());
            k.Owner = ids[0]; k.OtherOwner = ids.Count > 1 ? ids[1] : ids[0];
            k.EmptyOwner = ids.FirstOrDefault(i => !invCount.ContainsKey(i));
            k.MissingEntity = rt.World.NextEntityId + 1_000_000; k.MissingInstance = rt.World.NextInventoryInstanceId + 1_000_000;
            k.NextInventory = rt.World.NextInventoryInstanceId; k.NextEntity = rt.World.NextEntityId;
            k.Consumable = m.ItemDefinitions.Where(x => x.ItemType == ItemType.Consumable).Select(x => x.ItemId).DefaultIfEmpty(0).Min();
            k.Weapon = m.ItemDefinitions.Where(x => x.ItemType == ItemType.Weapon).Select(x => x.ItemId).DefaultIfEmpty(0).Min();
            k.Armor = m.ItemDefinitions.Where(x => x.ItemType == ItemType.Armor).Select(x => x.ItemId).DefaultIfEmpty(0).Min();
            k.DefinitionId = m.CharacterDefinitions.Select(x => x.DefinitionId).Min();
            k.ZoneId = m.ZoneDefinitions.Select(x => x.ZoneId).Min();
            var other = rt.Inventory.Where(i => i.OwnerId != k.Owner).OrderBy(i => i.InstanceId).FirstOrDefault();
            k.OtherInstance = other?.InstanceId ?? 0;
            var sd = m.StatusDefinitions.OrderBy(x => x.StatusId).FirstOrDefault();
            if (sd != null) { k.StatusId = sd.StatusId; k.StatusMax = sd.MaxStacks; }
            k.Party = rt.PartyMembers.Select(p => p.PartyId).DefaultIfEmpty(0).Min();
            var quests = rt.Quests.Where(q => q.State == QuestProgressState.InProgress).OrderBy(q => q.EntityId).ThenBy(q => q.QuestId).ToList();
            var qdef = m.QuestDefinitions.ToDictionary(x => x.QuestId);
            if (quests.Count > 0) { k.QuestEntity = quests[0].EntityId; k.QuestId = quests[0].QuestId; k.QuestRequired = qdef[k.QuestId].RequiredProgress; }
            var second = quests.FirstOrDefault(q => q.EntityId != k.QuestEntity);
            if (second != null) { k.QuestEntity2 = second.EntityId; k.QuestId2 = second.QuestId; k.QuestRequired2 = qdef[k.QuestId2].RequiredProgress; }
            k.QuestMissing = m.QuestDefinitions.Select(x => x.QuestId).DefaultIfEmpty(0).Max() + 1_000;
            // 참조가 가장 많은 Entity (삭제 시 장비→인벤토리, 상태, 관계(양방향), 파티, 속성 정리를 한꺼번에 검증)
            int Score(int id) => rt.Inventory.Count(x => x.OwnerId == id) + rt.Equipment.Count(x => x.EntityId == id) * 3 + rt.Statuses.Count(x => x.EntityId == id)
                + rt.Relations.Count(x => x.SourceId == id || x.TargetId == id) * 2 + rt.PartyMembers.Count(x => x.EntityId == id) * 2 + rt.Attributes.Count(x => x.EntityId == id);
            k.HeavyEntity = ids.Where(i => i != k.Owner && i != k.OtherOwner && i != k.QuestEntity && i != k.QuestEntity2).OrderByDescending(Score).ThenBy(i => i).First();
            return k;
        }
    }

    public static class ColdScripts
    {
        static TraceCommand C(ColdOp op, int entity = 0, int a = 0, int b = 0, int c = 0, int mode = 0, int failAfter = 0, float x = 0, float y = 0, float z = 0, int category = 0) =>
            TraceCommand.FromCold(new ColdCommand { Op = op, EntityId = entity, A = a, B = b, C = c, Mode = mode, FailAfter = failAfter, X = x, Y = y, Z = z, Category = category });

        /// <summary>연산 하나의 정합성 시나리오. 지원하지 않는 Complexity는 호출하지 않는다.</summary>
        public static List<TraceCommand> Script(CanonicalDataSet d, ColdOp op, ColdFixtureKeys k)
        {
            var s = new List<TraceCommand>();
            int ni = k.NextInventory;
            void H(HotOp h, int entity, int key = 0) => s.Add(TraceCommand.FromHot(h, entity, key));
            switch (op)
            {
                case ColdOp.C01:
                    s.Add(C(op, k.Owner, 1, 0)); s.Add(C(op, k.Owner, 3, 0)); s.Add(C(op, k.Owner, 1, (int)ItemType.Consumable)); s.Add(C(op, k.Owner, 5, 0));
                    s.Add(C(op, k.Owner, 6, 0)); s.Add(C(op, k.MissingEntity, 1, 0));
                    if (k.EmptyOwner != 0) s.Add(C(op, k.EmptyOwner, 1, 0));
                    s.Add(C(op, k.OtherOwner, 1, 99)); // 잘못된 ItemType → 빈 결과
                    break;
                case ColdOp.C02:
                    s.Add(C(op, 0, 3, 40, 0)); s.Add(C(op, 0, 1, 1000, 0)); s.Add(C(op, 0, 6, 100, 0)); s.Add(C(op, 0, 3, 40, (int)ItemType.Weapon)); s.Add(C(op, 0, 5, 0, 0)); s.Add(C(op, 0, 1, 1000, 99));
                    break;
                case ColdOp.C03:
                    s.Add(C(op, k.Owner, k.Consumable, 2)); s.Add(C(op, k.Owner, k.Weapon, 1)); s.Add(C(op, k.MissingEntity, k.Consumable, 1)); s.Add(C(op, k.Owner, k.Consumable + 1_000_000, 1));
                    s.Add(C(op, k.Owner, k.Consumable, 0)); s.Add(C(op, k.Owner, k.Consumable, -1));
                    s.Add(C(ColdOp.C01, k.Owner, 1, 0)); H(HotOp.H01, k.Owner);
                    break;
                case ColdOp.C04:
                    s.Add(C(ColdOp.C03, k.Owner, k.Consumable, 2)); int a = ni++;
                    s.Add(C(op, k.Owner, a, 1)); s.Add(C(ColdOp.C01, k.Owner, 1, (int)ItemType.Consumable)); s.Add(C(op, k.Owner, a, 1)); s.Add(C(op, k.Owner, a, 1));
                    s.Add(C(ColdOp.C03, k.Owner, k.Consumable, 1)); int b = ni++;
                    s.Add(C(op, k.Owner, b, 2)); s.Add(C(op, k.OtherOwner, b, 1)); s.Add(C(op, k.Owner, b, 0));
                    s.Add(C(ColdOp.C03, k.Owner, k.Weapon, 1)); int w = ni++; s.Add(C(op, k.Owner, w, 1));
                    s.Add(C(op, k.Owner, k.MissingInstance, 1)); s.Add(C(ColdOp.C01, k.Owner, 1, 0));
                    break;
                case ColdOp.C05:
                    s.Add(C(ColdOp.C03, k.Owner, k.Weapon, 1)); int wn = ni++; s.Add(C(ColdOp.C03, k.Owner, k.Armor, 1)); int an = ni++;
                    s.Add(C(op, k.Owner, (int)SlotType.MainHand, wn)); H(HotOp.H05, k.Owner);
                    s.Add(C(op, k.Owner, (int)SlotType.MainHand, wn));
                    s.Add(C(op, k.Owner, (int)SlotType.Body, an)); s.Add(C(op, k.Owner, (int)SlotType.Body, wn)); s.Add(C(op, k.Owner, (int)SlotType.MainHand, an));
                    if (k.OtherInstance != 0) s.Add(C(op, k.Owner, (int)SlotType.MainHand, k.OtherInstance));
                    s.Add(C(op, k.Owner, (int)SlotType.MainHand, k.MissingInstance)); s.Add(C(op, k.Owner, 9, wn)); s.Add(C(op, k.MissingEntity, (int)SlotType.MainHand, wn));
                    s.Add(C(op, k.Owner, (int)SlotType.MainHand, 0, 0, 1)); H(HotOp.H05, k.Owner); s.Add(C(op, k.Owner, (int)SlotType.MainHand, 0, 0, 1));
                    s.Add(C(ColdOp.C01, k.Owner, 1, 0));
                    break;
                case ColdOp.C06:
                {
                    int n1 = d.Runtime.World.NextStatusInstanceId;
                    s.Add(C(op, k.Owner, k.StatusId, 1, 2)); H(HotOp.H06, k.Owner, n1);
                    s.Add(C(op, k.Owner, k.StatusId, k.StatusMax, 3)); // 합계 초과
                    if (k.StatusMax > 1) { s.Add(C(op, k.Owner, k.StatusId, k.StatusMax - 1, 1)); H(HotOp.H06, k.Owner, n1 + 1); H(HotOp.H06, k.Owner, n1 + 1); }
                    H(HotOp.H06, k.Owner, n1); H(HotOp.H06, k.Owner, n1); // 마지막 틱 → 제거
                    s.Add(C(op, k.Owner, k.StatusId, 1, 4)); int n3 = n1 + (k.StatusMax > 1 ? 2 : 1);
                    s.Add(C(op, k.OtherOwner, n3, 0, 0, 1)); s.Add(C(op, k.Owner, n3, 0, 0, 1)); s.Add(C(op, k.Owner, n3, 0, 0, 1));
                    s.Add(C(op, k.Owner, k.StatusId, 0, 3)); s.Add(C(op, k.Owner, k.StatusId, 1, 0)); s.Add(C(op, k.Owner, k.StatusId + 1_000_000, 1, 3)); s.Add(C(op, k.MissingEntity, k.StatusId, 1, 3));
                    break;
                }
                case ColdOp.C07:
                    s.Add(C(op, k.Party)); s.Add(C(op, k.Party + 1_000_000));
                    break;
                case ColdOp.C08:
                    if (k.QuestId == 0) break;
                    s.Add(C(op, k.QuestEntity, k.QuestId, 1)); s.Add(C(op, k.QuestEntity, k.QuestId, k.QuestRequired)); s.Add(C(op, k.QuestEntity, k.QuestId, 1)); s.Add(C(op, k.QuestEntity, k.QuestId, 0, 0, 1));
                    s.Add(C(ColdOp.C01, k.QuestEntity, 1, 0));
                    if (k.QuestId2 != 0)
                    {
                        s.Add(C(op, k.QuestEntity2, k.QuestId2, 0, 0, 1)); // 완료되지 않은 퀘스트의 보상만 요청 → Rejected
                        s.Add(C(op, k.QuestEntity2, k.QuestId2, k.QuestRequired2, 0, 0, 1)); // 보상 1건 지급 뒤 강제 실패 → 전체 복구
                        s.Add(C(ColdOp.C01, k.QuestEntity2, 1, 0)); H(HotOp.H01, k.QuestEntity2);
                        s.Add(C(op, k.QuestEntity2, k.QuestId2, k.QuestRequired2)); // 같은 세션 재시도 성공
                    }
                    s.Add(C(op, k.QuestEntity, k.QuestMissing, 1)); s.Add(C(op, k.MissingEntity, k.QuestId, 1));
                    break;
                case ColdOp.C09:
                {
                    int ne = k.NextEntity;
                    s.Add(C(ColdOp.C10)); s.Add(C(op, 0, k.DefinitionId, k.ZoneId, 0, 0, 0, 12.5f, -3.25f, 1f));
                    H(HotOp.H01, ne); H(HotOp.H04, ne); s.Add(TraceCommand.FromHot(HotOp.H03, ne, 0, 0, 20.5f, 8.25f));
                    s.Add(TraceCommand.FromHot(HotOp.H09, 0, k.ZoneId, 0, 20f, 8f, 21f, 9f));
                    s.Add(C(ColdOp.C10)); if (ColdOps.IsSupported(ColdOp.C03, d.Complexity)) s.Add(C(ColdOp.C03, ne, k.Consumable, 1));
                    s.Add(C(op, ne, 0, 0, 0, 1)); s.Add(C(op, ne, 0, 0, 0, 1)); H(HotOp.H01, ne); s.Add(C(ColdOp.C10));
                    s.Add(C(op, 0, k.DefinitionId + 1_000_000, k.ZoneId)); s.Add(C(op, 0, k.DefinitionId, k.ZoneId + 1_000_000)); s.Add(C(op, 0, k.DefinitionId, k.ZoneId, 0, 0, 0, float.NaN, 0, 0));
                    s.Add(C(op, k.HeavyEntity, 0, 0, 0, 1)); H(HotOp.H01, k.HeavyEntity); if (HotOps.IsSupported(HotOp.H05, d.Complexity)) H(HotOp.H05, k.HeavyEntity); s.Add(C(ColdOp.C10));
                    s.Add(C(op, 0, k.DefinitionId, k.ZoneId, 0, 0, 0, 1f, 2f, 3f)); // ID 카운터 재사용 없음
                    break;
                }
                case ColdOp.C10:
                    s.Add(C(op)); s.Add(C(ColdOp.M01, k.Owner, 5, 2)); s.Add(C(op));
                    break;
            }
            return s;
        }
    }
}
