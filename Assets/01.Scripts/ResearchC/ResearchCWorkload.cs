using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchC
{
    public static class CConst
    {
        public const long HighTick = (long)int.MaxValue + 4;
        public const int StartTurn = 7;
        public const ulong HighRandom = 0xFEDCBA9876543210UL;
    }

    /// <summary>C 전용 fixture: 유효한 원본을 복제하고 Tick(>Int32), Turn>0, 상위 비트 RandomState를 설정한다. Master는 호출자가 바꿀 수 있다.</summary>
    public static class CFixture
    {
        public static RuntimeData WithHighWorld(RuntimeData src)
        {
            var rt = CanonicalClone.Runtime(src);
            rt.World.CurrentTick = CConst.HighTick; rt.World.CurrentTurn = CConst.StartTurn; rt.World.RandomState = CConst.HighRandom;
            return rt;
        }

        /// <summary>진행 중인 첫 퀘스트에 두 번째 보상을 더한 Master (원본 Master 목록은 바꾸지 않는다). 퀘스트가 없으면 null.</summary>
        public static MasterData MultiRewardMaster(CanonicalDataSet src, RuntimeData rt, out QuestState quest)
        {
            var qs = rt.Quests.Where(q => q.State == QuestProgressState.InProgress).OrderBy(q => q.EntityId).ThenBy(q => q.QuestId).FirstOrDefault();
            quest = qs;
            if (qs == null) return null;
            var m = src.Master;
            var first = m.QuestRewards.First(r => r.QuestId == qs.QuestId);
            var extra = m.ItemDefinitions.First(i => i.ItemId != first.ItemId && !m.QuestRewards.Any(r => r.QuestId == qs.QuestId && r.ItemId == i.ItemId));
            var input = new MasterDataInput();
            input.CharacterDefinitions.AddRange(m.CharacterDefinitions); input.ZoneDefinitions.AddRange(m.ZoneDefinitions); input.ItemDefinitions.AddRange(m.ItemDefinitions);
            input.ItemTags.AddRange(m.ItemTags); input.StatusDefinitions.AddRange(m.StatusDefinitions); input.EffectDefinitions.AddRange(m.EffectDefinitions); input.ItemEffectLinks.AddRange(m.ItemEffectLinks);
            input.SkillDefinitions.AddRange(m.SkillDefinitions); input.SkillEffectLinks.AddRange(m.SkillEffectLinks); input.QuestDefinitions.AddRange(m.QuestDefinitions); input.QuestRewards.AddRange(m.QuestRewards);
            input.QuestRewards.Add(new QuestReward(qs.QuestId, extra.ItemId, 2)); input.LootTableEntries.AddRange(m.LootTableEntries);
            return new MasterData(input);
        }
    }

    /// <summary>턴 하나: 같은 입력을 모든 비교군이 같은 순서로 실행한다.</summary>
    public sealed class CTurn
    {
        public string Name; public TraceCommand[] Commands; public string Hash;
        public static CTurn Of(string name, IEnumerable<TraceCommand> cmds) { var a = cmds.ToArray(); return new CTurn { Name = name, Commands = a, Hash = TraceRunner.Hash(a) }; }
    }

    /// <summary>읽기 전용 관측(Probe). 서명 문자열로 변경 전/중/후를 대조한다.</summary>
    public sealed class Probe
    {
        public string Name; public Func<HotPathSession, string> Read;

        static readonly HotResult shared = new HotResult();
        public static Probe Cmd(TraceCommand c) => new Probe { Name = c.Name, Read = s => { TraceRunner.Run(s, c, shared); var l = new List<int>(); shared.AppendTo(l); return string.Join(",", l); } };
        public static Probe Position(int entity) => new Probe { Name = "Pos" + entity, Read = s => s.PeekPosition(entity, out float x, out float y) ? $"{x:R},{y:R}" : "none" };
        public static Probe Status(int entity, int instance) => new Probe { Name = "Status" + instance, Read = s => s.PeekStatus(entity, instance, out int rem) ? rem.ToString() : "none" };
        public static string Signature(HotPathSession s, IReadOnlyList<Probe> probes) => string.Join("|", probes.Select(p => p.Read(s)));
    }

    /// <summary>C-R01~R07의 미커밋 시나리오. Mutations는 열린 틱 안에서 실행하고, Probes는 변경 전·중·후 관측한다.</summary>
    public sealed class UncommittedScenario
    {
        public string Id, Title; public DataComplexity MinComplexity = DataComplexity.C1_Low;
        public TraceCommand[] Mutations; public Probe[] Probes;
        public bool ExpectChange = true;
    }

    public static class CScenarios
    {
        static TraceCommand Cold(ColdOp op, int entity = 0, int a = 0, int b = 0, int c = 0, int mode = 0, int failAfter = 0) =>
            TraceCommand.FromCold(new ColdCommand { Op = op, EntityId = entity, A = a, B = b, C = c, Mode = mode, FailAfter = failAfter });
        static TraceCommand Hot(HotOp op, int entity = 0, int key = 0, int amount = 0, float x = 0, float y = 0, float x2 = 0, float y2 = 0) => TraceCommand.FromHot(op, entity, key, amount, x, y, x2, y2);

        public static List<UncommittedScenario> Build(CanonicalDataSet d, ColdFixtureKeys k)
        {
            var rt = d.Runtime; var list = new List<UncommittedScenario>();
            var ids = rt.Entities.Select(e => e.EntityId).OrderBy(x => x).ToArray();
            var hpOf = rt.Entities.ToDictionary(e => e.EntityId, e => e.CurrentHp);
            int target = ids.First(i => hpOf[i] > 2);
            int zoneOf(int id) => rt.Transforms.First(t => t.EntityId == id).ZoneId;

            list.Add(new UncommittedScenario
            {
                Id = "C-R01", Title = "HP·MP 변경",
                Mutations = new[] { Hot(HotOp.H02, target, 0, 1), Cold(ColdOp.M01, target, 1, 1) },
                Probes = new[] { Probe.Cmd(Hot(HotOp.H01, target)), Probe.Cmd(Hot(HotOp.H04, target)) },
            });
            int zone = zoneOf(target);
            list.Add(new UncommittedScenario
            {
                Id = "C-R02", Title = "좌표 변경",
                Mutations = new[] { Hot(HotOp.H03, target, 0, 0, 1234.5f, -77.25f) },
                Probes = new[] { Probe.Position(target), Probe.Cmd(Hot(HotOp.H09, 0, zone, 0, 1230f, -80f, 1240f, -70f)) },
            });
            list.Add(new UncommittedScenario
            {
                Id = "C-R05", Title = "치명 피해(사망)",
                Mutations = new[] { Hot(HotOp.H02, target, 0, hpOf[target] + 1000) },
                Probes = new[] { Probe.Cmd(Hot(HotOp.H01, target)) },
            });
            var sixteen = ids.Take(16).ToArray();
            list.Add(new UncommittedScenario
            {
                Id = "C-R06", Title = "광역 전투(16 Entity 피해+이동)",
                Mutations = sixteen.Select(i => Hot(HotOp.H02, i, 0, 1)).Concat(sixteen.Select((i, n) => Hot(HotOp.H03, i, 0, 0, 900f + n, -900f - n))).ToArray(),
                Probes = sixteen.Select(i => Probe.Cmd(Hot(HotOp.H01, i))).Concat(sixteen.Select(i => Probe.Position(i))).ToArray(),
            });

            if (ColdOps.IsSupported(ColdOp.C03, d.Complexity))
            {
                int ni = k.NextInventory;
                var mut = new List<TraceCommand> { Cold(ColdOp.C03, k.Owner, k.Consumable, 2), Cold(ColdOp.C04, k.Owner, ni, 1), Cold(ColdOp.C04, k.Owner, ni, 1), Cold(ColdOp.C03, k.Owner, k.Consumable, 1) };
                var existing = rt.Inventory.FirstOrDefault(i => d.Master.ItemDefinitions.First(x => x.ItemId == i.ItemId).ItemType == ItemType.Consumable);
                if (existing != null) { mut.Add(Cold(ColdOp.C04, existing.OwnerId, existing.InstanceId, Math.Max(1, existing.Quantity - 1))); mut.Add(Cold(ColdOp.C04, existing.OwnerId, existing.InstanceId, existing.Quantity)); }
                var probes = new List<Probe> { Probe.Cmd(Cold(ColdOp.C01, k.Owner, 1, 0)), Probe.Cmd(Hot(HotOp.H05, k.Owner)), Probe.Cmd(Cold(ColdOp.C10)) };
                if (existing != null) probes.Add(Probe.Cmd(Cold(ColdOp.C01, existing.OwnerId, 1, 0)));
                list.Add(new UncommittedScenario { Id = "C-R03", Title = "소비/획득", MinComplexity = DataComplexity.C2_Mid, Mutations = mut.ToArray(), Probes = probes.ToArray() });

                int ns = d.Runtime.World.NextStatusInstanceId;
                var smut = new List<TraceCommand> { Cold(ColdOp.C06, k.Owner, k.StatusId, 1, 3), Hot(HotOp.H06, k.Owner, ns), Hot(HotOp.H06, k.Owner, ns), Hot(HotOp.H06, k.Owner, ns) };
                var sprobes = new List<Probe> { Probe.Status(k.Owner, ns), Probe.Cmd(Cold(ColdOp.C10)) };
                var live = rt.Statuses.OrderBy(s => s.InstanceId).FirstOrDefault();
                if (live != null) { smut.Add(Hot(HotOp.H06, live.EntityId, live.InstanceId)); sprobes.Add(Probe.Status(live.EntityId, live.InstanceId)); }
                if (d.Complexity == DataComplexity.C3_High)
                {
                    var cd = rt.Skills.OrderBy(s => s.EntityId).ThenBy(s => s.SkillId).FirstOrDefault(s => s.RemainingCooldown > 0);
                    var zero = rt.Skills.OrderBy(s => s.EntityId).ThenBy(s => s.SkillId).FirstOrDefault(s => s.RemainingCooldown == 0);
                    foreach (var sk in new[] { cd, zero }.Where(x => x != null)) { smut.Add(Hot(HotOp.H07, sk.EntityId, sk.SkillId)); } // H07은 쿨다운을 줄이는 쓰기라 Probe로 쓰지 않는다 (전체 해시가 복구를 대조)
                }
                list.Add(new UncommittedScenario { Id = "C-R04", Title = "상태이상 추가/제거/쿨다운", MinComplexity = DataComplexity.C2_Mid, Mutations = smut.ToArray(), Probes = sprobes.ToArray() });
            }
            return list;
        }

        /// <summary>C09로 참조가 가장 많은 Entity를 삭제하고 새 Entity를 만든다 (삭제 cascade·ID counter 복구용 fixture).</summary>
        public static CTurn HeavyDeleteTurn(CanonicalDataSet d, ColdFixtureKeys k)
        {
            var cmds = new List<TraceCommand>
            {
                Cold(ColdOp.C09, k.HeavyEntity, 0, 0, 0, 1),
                TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C09, A = k.DefinitionId, B = k.ZoneId, X = 5f, Y = 6f, Z = 7f }),
                Cold(ColdOp.C10),
            };
            return CTurn.Of("C09Heavy", cmds);
        }

        /// <summary>C3: 퀘스트 진행·완료·보상 지급 (다중 보상은 fixture Master에 두 번째 보상이 있을 때).</summary>
        public static CTurn QuestTurn(ColdFixtureKeys k) => CTurn.Of("Quest", new[]
        {
            Cold(ColdOp.C08, k.QuestEntity, k.QuestId, k.QuestRequired), Cold(ColdOp.C01, k.QuestEntity, 1, 0), Cold(ColdOp.C08, k.QuestEntity, k.QuestId, 1),
        });

        public static CTurn StatusTurn(CanonicalDataSet d, ColdFixtureKeys k) => CTurn.Of("Status", new[]
        {
            Cold(ColdOp.C06, k.Owner, k.StatusId, 1, 4), Cold(ColdOp.C03, k.Owner, k.Consumable, 3), Hot(HotOp.H06, k.Owner, d.Runtime.World.NextStatusInstanceId),
        });

        /// <summary>이력 검증 턴: Mixed 턴(HP·MP·이동·장비·상태·쿨다운·인벤토리) 사이에 C09/C06/C08 복합 턴을 끼운다. 모든 비교군이 같은 입력을 쓴다.</summary>
        public static List<CTurn> HistoryTurns(CanonicalDataSet d, ColdFixtureKeys k, int count, int commandsPerTurn, int stream)
        {
            var mixed = MixedTraceGenerator.Generate(d, new MixedProfile { CommandsPerTick = commandsPerTurn }, count, stream);
            var special = new List<CTurn> { HeavyDeleteTurn(d, k) };
            if (ColdOps.IsSupported(ColdOp.C06, d.Complexity)) special.Add(StatusTurn(d, k));
            if (ColdOps.IsSupported(ColdOp.C08, d.Complexity) && k.QuestId != 0) special.Add(QuestTurn(k));
            var turns = new List<CTurn>();
            for (int i = 0; i < count; i++)
                turns.Add(i % 3 == 1 && i / 3 < special.Count ? special[i / 3] : CTurn.Of("Mixed" + i, mixed.Ticks[i]));
            return turns;
        }
    }
}
