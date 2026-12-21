using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>연구 B Hot-Path 연산 (명세 §12.3, Phase 4 공통 연산 계약).</summary>
    public enum HotOp { H01 = 1, H02, H03, H04, H05, H06, H07, H08, H09, H10 }

    /// <summary>결과 상태 코드. 연산별 의미는 <see cref="HotOps"/> 주석을 따른다.</summary>
    public static class HotCode
    {
        public const int NotFound = 0;
        public const int Ok = 1;
        public const int NotEquipped = 2; // H05
        public const int Expired = 2;     // H06, H10.V3
        public const int RolledBack = 3;  // H08, H10
    }

    public static class HotOps
    {
        public static readonly HotOp[] All = (HotOp[])Enum.GetValues(typeof(HotOp));

        /// <summary>H05·H06·H10은 C2부터, H07은 C3부터 지원한다.</summary>
        public static DataComplexity MinComplexity(HotOp op)
        {
            switch (op)
            {
                case HotOp.H05: case HotOp.H06: case HotOp.H10: return DataComplexity.C2_Mid;
                case HotOp.H07: return DataComplexity.C3_High;
                default: return DataComplexity.C1_Low;
            }
        }

        public static bool IsSupported(HotOp op, DataComplexity c) => (int)c >= (int)MinComplexity(op);

        public static string Title(HotOp op)
        {
            switch (op)
            {
                case HotOp.H01: return "단건 HP 조회";
                case HotOp.H02: return "단건 HP 변경";
                case HotOp.H03: return "좌표 변경";
                case HotOp.H04: return "전투 스탯 Projection";
                case HotOp.H05: return "장착 무기 및 효과 조회";
                case HotOp.H06: return "상태이상 지속시간 감소";
                case HotOp.H07: return "스킬 쿨다운 감소";
                case HotOp.H08: return "다중 엔티티 배치 갱신";
                case HotOp.H09: return "범위 내 엔티티 검색";
                default: return "피해 처리 트랜잭션";
            }
        }

        /// <summary>명령 생성 범주 이름. 첫 K개 명령은 범주를 순서대로 강제해 경계 사례를 항상 포함한다.</summary>
        public static string[] Categories(HotOp op)
        {
            switch (op)
            {
                case HotOp.H01: case HotOp.H03: case HotOp.H04: return new[] { "Existing", "MissingKey" };
                case HotOp.H02: return new[] { "Damage", "Lethal", "DeadTarget", "MissingKey" };
                case HotOp.H05: return new[] { "EquippedWithEffects", "EquippedNoEffects", "NotEquipped", "MissingKey" };
                case HotOp.H06: return new[] { "Decrement", "Expire", "WrongEntity", "MissingKey" };
                case HotOp.H07: return new[] { "Positive", "ZeroStaysZero", "MissingKey" };
                case HotOp.H08: return new[] { "Commit", "FailAfterWrites" };
                case HotOp.H09: return new[] { "Box", "PointBoundary", "EdgeBoundary", "Empty" };
                default: return new[] { "Commit", "CommitExpire", "MissingStatusRollback" };
            }
        }

        static int[] Weights(HotOp op)
        {
            switch (op)
            {
                case HotOp.H01: case HotOp.H03: case HotOp.H04: return new[] { 85, 15 };
                case HotOp.H02: return new[] { 60, 15, 10, 15 };
                case HotOp.H05: return new[] { 40, 20, 20, 20 };
                case HotOp.H06: return new[] { 45, 25, 10, 20 };
                case HotOp.H07: return new[] { 50, 30, 20 };
                case HotOp.H08: return new[] { 75, 25 };
                case HotOp.H09: return new[] { 50, 20, 15, 15 };
                default: return new[] { 60, 15, 25 };
            }
        }

        internal static int[] WeightsOf(HotOp op) => Weights(op);
    }

    /// <summary>재생 명령 한 건. H09는 X/Y = 최솟값, X2/Y2 = 최댓값(양 끝 포함)이다.</summary>
    public struct HotCommand
    {
        public HotOp Op;
        public int Category;
        public int EntityId;
        public int Key;      // H06·H10 StatusInstanceId, H07 SkillId, H09 ZoneId
        public int Amount;   // H02·H10 피해량 (양수)
        public float X, Y, X2, Y2;
        public int BatchStart; // H08 BatchIds 시작 위치
    }

    /// <summary>엔진이 채우는 재사용 결과 버퍼. 측정 구간에서 새로 할당하지 않는다.</summary>
    public sealed class HotResult
    {
        public const int ScalarCount = 9;
        public int Status, V0, V1, V2, V3, V4, V5, V6, V7;
        public readonly List<int> Items = new List<int>(1024);
        public readonly List<string> Names = new List<string>(); // C02 결과의 원문 Name, Items 행과 동일 순서.

        public void Clear()
        {
            Status = V0 = V1 = V2 = V3 = V4 = V5 = V6 = V7 = 0;
            Items.Clear();
            Names.Clear();
        }

        /// <summary>미리 확보한 평면 버퍼에 결과를 이어 쓴다 (측정 구간 밖).</summary>
        public void AppendTo(List<int> store)
        {
            store.Add(Status); store.Add(V0); store.Add(V1); store.Add(V2); store.Add(V3);
            store.Add(V4); store.Add(V5); store.Add(V6); store.Add(V7);
            store.Add(Items.Count);
            for (int i = 0; i < Items.Count; i++) store.Add(Items[i]);
            // 기존 Hot 결과 형식은 유지하고, Cold 문자열은 길이와 UTF-16 코드 단위로 손실 없이 대조한다.
            if (Names.Count > 0)
            {
                store.Add(Names.Count);
                foreach (string name in Names)
                {
                    store.Add(name.Length);
                    foreach (char ch in name) store.Add(ch);
                }
            }
        }
    }

    /// <summary>
    /// WorkloadSeed 100으로 한 번 만든 명령 배열. 모든 엔진이 같은 배열을 재생한다.
    /// 키 풀은 Canonical 실제 키를 오름차순으로 정렬해 만들고, 연산별 SplitMix64 스트림(streamId = 연산 번호)에서 뽑는다.
    /// </summary>
    public sealed class HotWorkload
    {
        public const int WorkloadSeed = 100;

        public readonly HotOp Op;
        public readonly int BatchSize;
        public readonly HotCommand[] Warmup;
        public readonly HotCommand[] Measure;
        public readonly int[] BatchIds;
        public readonly float[] BatchX, BatchY;
        /// <summary>범주별 키 풀이 비어 있어 생성할 수 없었던 범주 (데이터 특성).</summary>
        public readonly bool[] CategoryAvailable;

        HotWorkload(HotOp op, int batchSize, HotCommand[] warmup, HotCommand[] measure, List<int> ids, List<float> xs, List<float> ys, bool[] available)
        {
            Op = op; BatchSize = batchSize; Warmup = warmup; Measure = measure;
            BatchIds = ids.ToArray(); BatchX = xs.ToArray(); BatchY = ys.ToArray(); CategoryAvailable = available;
        }

        public static HotWorkload Create(CanonicalDataSet data, HotOp op, int warmupCount, int measureCount, int batchSize)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (warmupCount < 0 || measureCount <= 0) throw new ArgumentOutOfRangeException(nameof(measureCount));
            if (batchSize < 2) throw new ArgumentOutOfRangeException(nameof(batchSize), "배치는 2 Entity 이상이어야 실패 주입 전에 실제 변경이 생긴다");
            if (!HotOps.IsSupported(op, data.Complexity)) throw new InvalidOperationException($"{op}은 {data.Complexity}에서 Unsupported");
            var g = new Generator(data, op, batchSize);
            var warmup = new HotCommand[warmupCount];
            var measure = new HotCommand[measureCount];
            // 워밍업과 측정은 각각 원본 초기 상태에서 시작하므로 생성기 시뮬레이션도 단계마다 초기화한다.
            g.BeginPhase();
            for (int i = 0; i < warmupCount; i++) warmup[i] = g.Next(i);
            g.BeginPhase();
            for (int i = 0; i < measureCount; i++) measure[i] = g.Next(i);
            return new HotWorkload(op, batchSize, warmup, measure, g.BatchIds, g.BatchX, g.BatchY, g.Available);
        }

        sealed class Generator
        {
            readonly HotOp op;
            readonly int batchSize;
            SplitMix64 rng;
            readonly int[] weights;
            public readonly bool[] Available;
            public readonly List<int> BatchIds = new List<int>();
            public readonly List<float> BatchX = new List<float>(), BatchY = new List<float>();

            readonly int[] entityIds;
            readonly Dictionary<int, EntityState> entityById;
            readonly int maxEntityId, maxStatusInstanceId, maxSkillId, maxZoneId;
            readonly TransformState[] transforms;
            readonly int[] equippedWithEffects, equippedNoEffects, notEquipped;
            readonly StatusInstance[] statusesById;
            readonly SkillState[] skillPositive, skillZero;
            // 단계 내 시뮬레이션: 앞선 명령의 효과로 HP 0 Entity와 만료 직전 상태를 결정론적으로 만든다.
            readonly Dictionary<int, int> simHp = new Dictionary<int, int>();
            readonly Dictionary<int, int> simRemaining = new Dictionary<int, int>();
            int focusStatus;

            public Generator(CanonicalDataSet d, HotOp op, int batchSize)
            {
                this.op = op;
                this.batchSize = batchSize;
                rng = new SplitMix64(SplitMix64.StreamState((int)op, WorkloadSeed));
                weights = HotOps.WeightsOf(op);
                var r = d.Runtime;
                var m = d.Master;
                entityIds = r.Entities.Select(e => e.EntityId).OrderBy(x => x).ToArray();
                if (entityIds.Length < batchSize) throw new InvalidOperationException($"Entity {entityIds.Length}개 < 배치 {batchSize}");
                entityById = r.Entities.ToDictionary(e => e.EntityId);
                maxEntityId = entityIds[entityIds.Length - 1];
                transforms = r.Transforms.OrderBy(t => t.EntityId).ToArray();
                maxZoneId = m.ZoneDefinitions.Count == 0 ? 0 : m.ZoneDefinitions.Max(z => z.ZoneId);
                maxStatusInstanceId = r.Statuses.Count == 0 ? 0 : r.Statuses.Max(s => s.InstanceId);
                maxSkillId = m.SkillDefinitions.Count == 0 ? 0 : m.SkillDefinitions.Max(s => s.SkillId);

                var mainHand = r.Equipment.Where(e => e.SlotType == SlotType.MainHand).ToDictionary(e => e.EntityId, e => e.InstanceId);
                var itemOfInstance = r.Inventory.ToDictionary(i => i.InstanceId, i => i.ItemId);
                var linkedItems = new HashSet<int>(m.ItemEffectLinks.Select(l => l.ItemId));
                equippedWithEffects = entityIds.Where(id => mainHand.TryGetValue(id, out var inst) && linkedItems.Contains(itemOfInstance[inst])).ToArray();
                equippedNoEffects = entityIds.Where(id => mainHand.TryGetValue(id, out var inst) && !linkedItems.Contains(itemOfInstance[inst])).ToArray();
                notEquipped = entityIds.Where(id => !mainHand.ContainsKey(id)).ToArray();
                statusesById = r.Statuses.OrderBy(s => s.InstanceId).ToArray();
                var skills = r.Skills.OrderBy(s => s.EntityId).ThenBy(s => s.SkillId).ToArray();
                skillPositive = skills.Where(s => s.RemainingCooldown > 0).ToArray();
                skillZero = skills.Where(s => s.RemainingCooldown == 0).ToArray();

                Available = new bool[weights.Length];
                for (int c = 0; c < weights.Length; c++) Available[c] = HasPool(c);
                if (!Available.Any(a => a)) throw new InvalidOperationException($"{op}: 생성 가능한 명령 범주 없음");
            }

            bool HasPool(int c)
            {
                switch (op)
                {
                    case HotOp.H02: return true; // DeadTarget은 앞선 치명 피해로 생긴 HP 0 Entity를 쓴다.
                    case HotOp.H03: case HotOp.H09: return transforms.Length > 0;
                    case HotOp.H05: return c == 0 ? equippedWithEffects.Length > 0 : c == 1 ? equippedNoEffects.Length > 0 : c == 2 ? notEquipped.Length > 0 : true;
                    case HotOp.H06: return c == 3 || (statusesById.Length > 0 && (c != 2 || entityIds.Length > 1));
                    case HotOp.H07: return c == 0 ? skillPositive.Length > 0 : c == 1 ? skillZero.Length > 0 : true;
                    case HotOp.H10: return statusesById.Length > 0;
                    default: return true;
                }
            }

            int Choose(int index)
            {
                int k = weights.Length;
                if (index < k)
                    for (int j = 0; j < k; j++)
                    {
                        int c = (index + j) % k;
                        if (Available[c]) return c;
                    }
                int total = 0;
                for (int c = 0; c < k; c++) if (Available[c]) total += weights[c];
                int roll = rng.NextInt(0, total);
                for (int c = 0; c < k; c++)
                {
                    if (!Available[c]) continue;
                    if (roll < weights[c]) return c;
                    roll -= weights[c];
                }
                throw new InvalidOperationException("범주 선택 실패");
            }

            T Pick<T>(IReadOnlyList<T> list) => list[rng.NextInt(0, list.Count)];
            int MissingEntity() => maxEntityId + 1 + rng.NextInt(0, 8);
            float Coord() => rng.NextInt(-10000, 10001) / 16f; // 생성기와 같은 1/16 격자: float·JSON REAL로 정확히 표현된다.
            int Damage() => rng.NextInt(1, 31);

            public HotCommand Next(int index)
            {
                int c = Choose(index);
                var cmd = new HotCommand { Op = op, Category = c };
                switch (op)
                {
                    case HotOp.H01:
                    case HotOp.H04:
                        cmd.EntityId = c == 0 ? Pick(entityIds) : MissingEntity();
                        break;
                    case HotOp.H02:
                        if (c == 3) { cmd.EntityId = MissingEntity(); cmd.Amount = Damage(); break; }
                        if (c == 2)
                        {
                            var dead = simHp.Where(kv => kv.Value == 0).Select(kv => kv.Key).OrderBy(x => x).ToList();
                            if (dead.Count == 0) cmd.Category = c = 1; // 아직 HP 0 Entity가 없으면 치명 피해로 만든다.
                            else cmd.EntityId = dead[rng.NextInt(0, dead.Count)];
                        }
                        if (c != 2) cmd.EntityId = Pick(entityIds);
                        cmd.Amount = c == 1 ? entityById[cmd.EntityId].MaxHp + 1 + rng.NextInt(0, 100) : Damage();
                        simHp[cmd.EntityId] = Math.Max(0, simHp[cmd.EntityId] - cmd.Amount);
                        break;
                    case HotOp.H03:
                        cmd.EntityId = c == 0 ? Pick(transforms).EntityId : MissingEntity();
                        cmd.X = Coord(); cmd.Y = Coord();
                        break;
                    case HotOp.H05:
                        cmd.EntityId = c == 0 ? Pick(equippedWithEffects) : c == 1 ? Pick(equippedNoEffects) : c == 2 ? Pick(notEquipped) : MissingEntity();
                        break;
                    case HotOp.H06:
                    {
                        if (c == 3) { cmd.EntityId = Pick(entityIds); cmd.Key = maxStatusInstanceId + 1 + rng.NextInt(0, 8); break; }
                        var s = c == 1 ? Focus() : LiveStatus(c == 0);
                        if (s == null) { cmd.Category = 3; cmd.EntityId = Pick(entityIds); cmd.Key = maxStatusInstanceId + 1; break; }
                        cmd.Key = s.InstanceId;
                        cmd.EntityId = c == 2 ? OtherEntity(s.EntityId) : s.EntityId;
                        if (c != 2) TickSim(s.InstanceId);
                        break;
                    }
                    case HotOp.H07:
                        if (c == 2)
                        {
                            cmd.EntityId = rng.NextInt(0, 2) == 0 ? MissingEntity() : Pick(entityIds);
                            cmd.Key = cmd.EntityId > maxEntityId ? Math.Max(1, maxSkillId) : maxSkillId + 1 + rng.NextInt(0, 8);
                            break;
                        }
                        var k = c == 0 ? Pick(skillPositive) : Pick(skillZero);
                        cmd.EntityId = k.EntityId; cmd.Key = k.SkillId;
                        break;
                    case HotOp.H08:
                        cmd.BatchStart = BatchIds.Count;
                        AppendBatch(c == 1);
                        break;
                    case HotOp.H09:
                        BuildBox(c, ref cmd);
                        break;
                    case HotOp.H10:
                    {
                        // 실패 범주는 실제 Entity의 HP를 먼저 바꾼 뒤 없는 상태 키에서 실패해 롤백을 확인한다.
                        var st = c == 1 ? Focus() : LiveStatus(false);
                        int owner = st?.EntityId ?? Pick(entityIds);
                        cmd.EntityId = owner;
                        cmd.Key = c == 2 || st == null ? maxStatusInstanceId + 1 + rng.NextInt(0, 8) : st.InstanceId;
                        if (st == null) cmd.Category = 2;
                        cmd.Amount = rng.NextInt(0, 10) == 0 ? entityById[owner].MaxHp + 1 : Damage();
                        if (cmd.Category != 2) TickSim(st.InstanceId);
                        break;
                    }
                }
                return cmd;
            }

            public void BeginPhase()
            {
                simHp.Clear();
                foreach (var e in entityById.Values) simHp[e.EntityId] = e.CurrentHp;
                simRemaining.Clear();
                foreach (var st in statusesById) simRemaining[st.InstanceId] = st.RemainingTicks;
                focusStatus = 0;
            }

            /// <summary>시뮬레이션상 살아 있는 상태 (decrementOnly면 남은 틱 &gt; 1). 없으면 null.</summary>
            StatusInstance LiveStatus(bool decrementOnly)
            {
                var live = statusesById.Where(st => simRemaining.TryGetValue(st.InstanceId, out int rem) && (!decrementOnly || rem > 1)).ToList();
                return live.Count == 0 ? null : live[rng.NextInt(0, live.Count)];
            }

            /// <summary>만료 범주: 남은 틱이 가장 적은 상태 하나를 만료될 때까지 계속 대상으로 삼는다.</summary>
            StatusInstance Focus()
            {
                if (focusStatus == 0 || !simRemaining.ContainsKey(focusStatus))
                {
                    focusStatus = 0;
                    int best = int.MaxValue;
                    foreach (var st in statusesById)
                        if (simRemaining.TryGetValue(st.InstanceId, out int rem) && rem < best) { best = rem; focusStatus = st.InstanceId; }
                    if (focusStatus == 0) return null;
                }
                return statusesById.First(st => st.InstanceId == focusStatus);
            }

            void TickSim(int instanceId)
            {
                if (!simRemaining.TryGetValue(instanceId, out int rem)) return;
                if (rem > 1) simRemaining[instanceId] = rem - 1; else simRemaining.Remove(instanceId);
            }

            int OtherEntity(int owner)
            {
                int id;
                do { id = Pick(entityIds); } while (id == owner);
                return id;
            }

            /// <summary>서로 다른 Entity batchSize개 (부분 Fisher–Yates). 실패 범주는 1..batchSize-1 위치를 없는 키로 바꿔 앞선 실제 변경 뒤에 실패한다.</summary>
            void AppendBatch(bool fail)
            {
                var pool = (int[])entityIds.Clone();
                for (int i = 0; i < batchSize; i++)
                {
                    int j = rng.NextInt(i, pool.Length);
                    (pool[i], pool[j]) = (pool[j], pool[i]);
                }
                int failAt = fail ? rng.NextInt(1, batchSize) : -1;
                for (int i = 0; i < batchSize; i++)
                {
                    BatchIds.Add(i == failAt ? MissingEntity() : pool[i]);
                    BatchX.Add(Coord());
                    BatchY.Add(Coord());
                }
            }

            void BuildBox(int c, ref HotCommand cmd)
            {
                var t = Pick(transforms);
                cmd.Key = t.ZoneId;
                switch (c)
                {
                    case 0:
                        float half = new[] { 32f, 128f, 400f }[rng.NextInt(0, 3)];
                        cmd.X = t.PosX - half; cmd.X2 = t.PosX + half; cmd.Y = t.PosY - half; cmd.Y2 = t.PosY + half;
                        break;
                    case 1: // 한 점 사각형: 양 끝 포함이면 최소한 기준 Entity가 나온다.
                        cmd.X = cmd.X2 = t.PosX; cmd.Y = cmd.Y2 = t.PosY;
                        break;
                    case 2: // 기준 좌표가 최소 경계에 정확히 걸린다.
                        float w = rng.NextInt(1, 2049) / 16f;
                        cmd.X = t.PosX; cmd.X2 = t.PosX + w; cmd.Y = t.PosY; cmd.Y2 = t.PosY + w;
                        break;
                    default:
                        if (rng.NextInt(0, 2) == 0) { cmd.Key = maxZoneId + 1; cmd.X = -1000f; cmd.X2 = 1000f; cmd.Y = -1000f; cmd.Y2 = 1000f; }
                        else { cmd.X = 5000f; cmd.X2 = 6000f; cmd.Y = 5000f; cmd.Y2 = 6000f; } // 생성 좌표 범위(±625) 밖
                        break;
                }
            }
        }
    }

    /// <summary>Canonical Runtime 깊은 복제. Master는 읽기 전용이므로 공유한다.</summary>
    public static class CanonicalClone
    {
        public static RuntimeData Runtime(RuntimeData r)
        {
            var w = r.World;
            var c = new RuntimeData(new WorldState(w.CurrentTick, w.CurrentTurn, w.RandomState, w.NextEntityId, w.NextInventoryInstanceId, w.NextStatusInstanceId));
            foreach (var x in r.Entities) c.Entities.Add(new EntityState(x.EntityId, x.DefinitionId, x.EntityType, x.Level, x.CurrentHp, x.MaxHp, x.CurrentMp, x.MaxMp, x.Attack, x.Defense, x.IsAlive));
            foreach (var x in r.Transforms) c.Transforms.Add(new TransformState(x.EntityId, x.ZoneId, x.PosX, x.PosY, x.PosZ));
            foreach (var x in r.Inventory) c.Inventory.Add(new InventoryEntry(x.InstanceId, x.OwnerId, x.ItemId, x.Quantity, x.Durability));
            foreach (var x in r.Equipment) c.Equipment.Add(new EquipmentState(x.EntityId, x.SlotType, x.InstanceId));
            foreach (var x in r.Statuses) c.Statuses.Add(new StatusInstance(x.InstanceId, x.EntityId, x.StatusId, x.Stacks, x.RemainingTicks));
            foreach (var x in r.Skills) c.Skills.Add(new SkillState(x.EntityId, x.SkillId, x.RemainingCooldown));
            foreach (var x in r.Quests) c.Quests.Add(new QuestState(x.EntityId, x.QuestId, x.Progress, x.State));
            foreach (var x in r.Relations) c.Relations.Add(new EntityRelation(x.SourceId, x.TargetId, x.RelationType));
            foreach (var x in r.PartyMembers) c.PartyMembers.Add(new PartyMember(x.PartyId, x.EntityId, x.Role));
            foreach (var x in r.Attributes) c.Attributes.Add(new EntityAttribute(x.EntityId, x.AttributeId, x.ValueType, x.IntValue, x.RealValue, x.TextValue));
            return c;
        }
    }
}
