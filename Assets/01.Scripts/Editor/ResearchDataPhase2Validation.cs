using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SQLiteMemoryEngine.ResearchData.Canonical;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 2 Canonical 생성기 검증. 메모리에서만 생성하며 Manifest 왕복은 시스템 임시 폴더에서 수행 후 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <임시 프로젝트> -executeMethod ResearchDataPhase2Validation.RunPhase2 -logFile <log>
/// </summary>
public static class ResearchDataPhase2Validation
{
    // 생성기 버전 1 · 해시 형식 버전 1의 회귀 기준 (S100, Seed 42, FixedV1). 알고리즘이 바뀌면 버전과 함께 갱신한다.
    const string ExpectedHashS100C2Fixed = "43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc";
    const string ExpectedHashS100C3Fixed = "8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd";

    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();

    public static void RunPhase2()
    {
        int exitCode;
        try
        {
            passed = failed = 0;
            log.Clear();
            log.AppendLine($"[Phase2] GeneratorVersion={CanonicalDataGenerator.GeneratorVersion}, HashFormatVersion={CanonicalStateHash.FormatVersion}, SchemaVersion={CanonicalDataSet.SchemaVersion}");
            RunInputAndPrng();
            RunGenerationS100();
            RunDeterminismAndAccumulation();
            RunHashSensitivity();
            RunManifest();
            RunLoad();
            log.AppendLine($"[Phase2] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase2] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static void ExpectThrows<TException>(string name, Action action) where TException : Exception
    {
        try
        {
            action();
            Check(name, false, "예외 없음");
        }
        catch (TException) { Check(name, true); }
        catch (Exception ex) { Check(name, false, $"다른 예외 {ex.GetType().Name}: {ex.Message}"); }
    }

    static CanonicalDataSpec Spec(DataScale scale, DataComplexity c, DistributionProfile d = Fixed, int seed = 42) =>
        new CanonicalDataSpec { RuntimeScale = scale, Complexity = c, Distribution = d, DataSeed = seed };

    static CanonicalGenerationResult Gen(DataScale scale, DataComplexity c, DistributionProfile d = Fixed, int seed = 42) =>
        CanonicalDataGenerator.Generate(Spec(scale, c, d, seed));

    static string Hash(CanonicalDataSet ds) => CanonicalStateHash.Compute(ds);

    // ---------------- 1. 입력·PRNG ----------------

    static void RunInputAndPrng()
    {
        log.AppendLine("[Phase2] 1. 입력·PRNG");
        var z = new SplitMix64(0);
        ulong o1 = z.Next(), o2 = z.Next();
        Check("SplitMix64 상태 0 출력 벡터", o1 == 0xE220A8397B1DCDAFUL && o2 == 0x6E789E6AA1B965F4UL, $"{o1:X16}, {o2:X16}");

        Check("스트림 초기 상태 = Mix((id<<32)|(uint)seed), 음수 Seed 비트 보존",
            SplitMix64.StreamState(1, -1) == SplitMix64.Mix(0x1_FFFF_FFFFUL) &&
            SplitMix64.StreamState(11, 42) == SplitMix64.Mix((11UL << 32) | 42UL) &&
            SplitMix64.StreamState(1, int.MinValue) == SplitMix64.Mix(0x1_8000_0000UL));
        var states = new[] { 42, 0, -1, int.MinValue, int.MaxValue }.Select(s => SplitMix64.StreamState(1, s)).ToList();
        Check("양수·0·음수 Seed 스트림 서로 다름", states.Distinct().Count() == states.Count);
        Check("스트림 ID별 초기 상태 서로 다름",
            new[] { 1, 2, 3, 11, 12, 13, 21 }.Select(id => SplitMix64.StreamState(id, 42)).Distinct().Count() == 7);

        var rng = SplitMix64.ForStream(99, 42);
        bool single = true;
        for (int i = 0; i < 100; i++) single &= rng.NextInt(7, 8) == 7;
        Check("NextInt 폭 1 범위", single);
        var seen = new HashSet<int>();
        bool inRange = true;
        for (int i = 0; i < 6000; i++) { int v = rng.NextInt(-3, 3); seen.Add(v); inRange &= v >= -3 && v < 3; }
        Check("NextInt [-3,3) 하한 포함·상한 제외", inRange && seen.SetEquals(new[] { -3, -2, -1, 0, 1, 2 }), string.Join(",", seen.OrderBy(v => v)));
        bool wide = true;
        for (int i = 0; i < 1000; i++) { int v = rng.NextInt(int.MinValue, int.MaxValue); wide &= v < int.MaxValue; }
        Check("NextInt 최대 폭 [int.Min, int.Max)", wide);
        ExpectThrows<ArgumentOutOfRangeException>("NextInt 빈 범위 거부 (5,5)", () => { var r = new SplitMix64(1); r.NextInt(5, 5); });
        ExpectThrows<ArgumentOutOfRangeException>("NextInt 역전 범위 거부 (5,4)", () => { var r = new SplitMix64(1); r.NextInt(5, 4); });

        var a = Enumerable.Range(0, 50).ToList();
        var b = Enumerable.Range(0, 50).ToList();
        var ra = SplitMix64.ForStream(5, 42);
        var rb = SplitMix64.ForStream(5, 42);
        ra.Shuffle(a); rb.Shuffle(b);
        Check("Shuffle 결정론·순열 보존", a.SequenceEqual(b) && a.OrderBy(v => v).SequenceEqual(Enumerable.Range(0, 50)) && !a.SequenceEqual(Enumerable.Range(0, 50)));

        var scales = new[] { (DataScale.S100, 100), (DataScale.S1K, 1000), (DataScale.S10K, 10000), (DataScale.S100K, 100000) };
        Check("Scale → 정확한 Entity 수", scales.All(s => Spec(s.Item1, C1).RuntimeEntityCount == s.Item2));

        ExpectThrows<ArgumentException>("S1M(1,000,000) 거부", () => CanonicalDataGenerator.Generate(Spec((DataScale)1_000_000, C1)));
        ExpectThrows<ArgumentException>("미정의 Scale 0 거부", () => CanonicalDataGenerator.Generate(Spec((DataScale)0, C1)));
        ExpectThrows<ArgumentException>("미정의 Complexity 3 거부", () => CanonicalDataGenerator.Generate(Spec(DataScale.S100, (DataComplexity)3)));
        ExpectThrows<ArgumentException>("미정의 Distribution 0 거부", () => CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1, (DistributionProfile)0)));
        ExpectThrows<ArgumentException>("미정의 MasterProfile 2 거부", () =>
            CanonicalDataGenerator.Generate(new CanonicalDataSpec { RuntimeScale = DataScale.S100, MasterProfile = (MasterProfile)2 }));
        ExpectThrows<ArgumentException>("DatasetId도 미정의 입력 거부", () => CanonicalDataGenerator.ComputeDatasetId(Spec((DataScale)1_000_000, C1)));
        ExpectThrows<ArgumentNullException>("null Spec 거부", () => CanonicalDataGenerator.Generate(null));
        var defaults = new CanonicalDataSpec();
        Check("기본 Spec: Seed 42, FixedV1, RuntimeDefaultV1",
            defaults.DataSeed == 42 && defaults.Distribution == Fixed && defaults.MasterProfile == MasterProfile.RuntimeDefaultV1);
    }

    // ---------------- 2. S100 생성·무결성 ----------------

    static readonly Dictionary<(DataComplexity, DistributionProfile), CanonicalGenerationResult> s100 =
        new Dictionary<(DataComplexity, DistributionProfile), CanonicalGenerationResult>();

    static void RunGenerationS100()
    {
        log.AppendLine("[Phase2] 2. S100 생성·무결성");
        const int n = 100;
        var expectedMaster = new Dictionary<DataComplexity, int> { [C1] = 5600, [C2] = 13500, [C3] = 19800 };
        var expectedRuntimeFixed = new Dictionary<DataComplexity, int> { [C1] = 201, [C2] = 1901, [C3] = 3851 };

        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            var res = s100[(c, d)] = Gen(DataScale.S100, c, d);
            var ds = res.DataSet;
            var m = ds.Master;
            var r = ds.Runtime;
            var mc = res.Manifest.LogicalRecordCounts;
            string tag = $"S100/{c}/{d}";

            var issues = CanonicalStateValidator.Validate(ds);
            Check($"{tag} 검증 이슈 없음", issues.Count == 0, string.Join("; ", issues.Take(5)));
            Check($"{tag} Master {expectedMaster[c]}건", m.TotalCount == expectedMaster[c] && mc.MasterTotal == m.TotalCount, $"{m.TotalCount}");
            Check($"{tag} Master 모델별 건수",
                m.CharacterDefinitions.Count == 500 && m.ItemDefinitions.Count == 5000 && m.ZoneDefinitions.Count == 100 &&
                m.ItemTags.Count == (c >= C2 ? 5000 : 0) && m.StatusDefinitions.Count == (c >= C2 ? 100 : 0) &&
                m.EffectDefinitions.Count == (c >= C2 ? 300 : 0) && m.ItemEffectLinks.Count == (c >= C2 ? 2500 : 0) &&
                m.SkillDefinitions.Count == (c >= C3 ? 1000 : 0) && m.SkillEffectLinks.Count == (c >= C3 ? 1000 : 0) &&
                m.QuestDefinitions.Count == (c >= C3 ? 2000 : 0) && m.QuestRewards.Count == (c >= C3 ? 2000 : 0) &&
                m.LootTableEntries.Count == (c >= C3 ? 300 : 0));
            Check($"{tag} Entity/Transform 1:1 = {n}",
                r.Entities.Count == n && r.Transforms.Count == n &&
                r.Entities.Select(e => e.EntityId).OrderBy(x => x).SequenceEqual(Enumerable.Range(1, n)) &&
                r.Transforms.Select(t => t.EntityId).OrderBy(x => x).SequenceEqual(Enumerable.Range(1, n)));

            var rar = res.Manifest.DistributionSummary.ItemRarity;
            Check($"{tag} 등급 분포 2500/1250/750/400/100",
                rar.Common == 2500 && rar.Uncommon == 1250 && rar.Rare == 750 && rar.Epic == 400 && rar.Legendary == 100 &&
                m.ItemDefinitions.Count(i => i.Rarity == ItemRarity.Legendary) == 100);

            var w = r.World;
            Check($"{tag} WorldState Tick/Turn 0, 스트림 21 초기 상태, NextEntityId {n + 1}",
                w.CurrentTick == 0 && w.CurrentTurn == 0 && w.RandomState == SplitMix64.StreamState(21, 42) && w.NextEntityId == n + 1);
            Check($"{tag} Inventory/Status 카운터",
                c == C1 ? w.NextInventoryInstanceId == 1 && w.NextStatusInstanceId == 1
                        : w.NextInventoryInstanceId == r.Inventory.Max(i => i.InstanceId) + 1 && w.NextStatusInstanceId == r.Statuses.Max(s => s.InstanceId) + 1,
                $"{w.NextInventoryInstanceId}/{w.NextStatusInstanceId}");

            Check($"{tag} Manifest 건수 = 실제 건수",
                mc.EntityState == r.Entities.Count && mc.InventoryEntry == r.Inventory.Count && mc.EquipmentState == r.Equipment.Count &&
                mc.StatusInstance == r.Statuses.Count && mc.SkillState == r.Skills.Count && mc.EntityAttribute == r.Attributes.Count &&
                mc.WorldState == 1 && mc.RuntimeTotal == r.TotalCount && mc.RuntimeTotalIncludesWorldState);

            if (c == C1)
            {
                Check($"{tag} Runtime 2N+1 = 201", r.TotalCount == 201, $"{r.TotalCount}");
                Check($"{tag} 인벤토리 구간 해당 없음(null)",
                    res.Manifest.DistributionSummary.InventoryOwnersByBucket == null && res.Manifest.DistributionSummary.InventoryTotal == null);
                continue;
            }

            var sizes = Enumerable.Range(1, n).Select(id => r.Inventory.Count(i => i.OwnerId == id)).ToArray();
            int expectedEquip = sizes.Count(s => s >= 1) + sizes.Count(s => s >= 2);
            var bk = res.Manifest.DistributionSummary.InventoryOwnersByBucket;
            Check($"{tag} 장비 = 인벤토리≥1 MainHand + ≥2 Body, 슬롯 2종",
                r.Equipment.Count == expectedEquip && r.Equipment.All(e => e.SlotType == SlotType.MainHand || e.SlotType == SlotType.Body) &&
                res.Manifest.DistributionSummary.EquipmentTotal == expectedEquip);
            Check($"{tag} 상태이상 엔티티당 서로 다른 3개, Stacks 1, RemainingTicks = DefaultDuration",
                r.Statuses.Count == 3 * n &&
                r.Statuses.GroupBy(s => s.EntityId).All(g => g.Count() == 3 && g.Select(s => s.StatusId).Distinct().Count() == 3) &&
                r.Statuses.All(s => s.Stacks == 1 && s.RemainingTicks == m.StatusDefinitions[s.StatusId - 1].DefaultDuration));
            Check($"{tag} Inventory/Status ID 1부터 연속",
                r.Inventory.Select(i => i.InstanceId).SequenceEqual(Enumerable.Range(1, r.Inventory.Count)) &&
                r.Statuses.Select(s => s.InstanceId).SequenceEqual(Enumerable.Range(1, r.Statuses.Count)));

            if (d == Fixed)
            {
                Check($"{tag} FixedV1 인벤토리 12N, 장비 2N", r.Inventory.Count == 12 * n && r.Equipment.Count == 2 * n && sizes.All(s => s == 12));
                Check($"{tag} FixedV1 구간(Normal 100)", bk.Normal == n && bk.Empty + bk.Small + bk.Large + bk.Extreme == 0);
                Check($"{tag} Runtime 고정 건수 {expectedRuntimeFixed[c]}", r.TotalCount == expectedRuntimeFixed[c], $"{r.TotalCount}");
            }
            else
            {
                Check($"{tag} WeightedV1 구간 소유자 10/40/40/9/1",
                    bk.Empty == 10 && bk.Small == 40 && bk.Normal == 40 && bk.Large == 9 && bk.Extreme == 1,
                    $"{bk.Empty}/{bk.Small}/{bk.Normal}/{bk.Large}/{bk.Extreme}");
                Check($"{tag} WeightedV1 크기 범위 0~100, 총합 = Manifest",
                    sizes.All(s => s >= 0 && s <= 100) && res.Manifest.DistributionSummary.InventoryTotal == r.Inventory.Count);
                int fixedOther = expectedRuntimeFixed[c] - 14 * n;
                Check($"{tag} WeightedV1 Runtime = 고정 합계의 인벤토리·장비 교체",
                    r.TotalCount == fixedOther + r.Inventory.Count + r.Equipment.Count, $"{r.TotalCount}");
            }

            if (c == C3)
            {
                Check($"{tag} 스킬 6·퀘스트 3 고유, 퀘스트 InProgress·목표 미만",
                    r.Skills.Count == 6 * n && r.Quests.Count == 3 * n &&
                    r.Skills.GroupBy(s => s.EntityId).All(g => g.Count() == 6) &&
                    r.Quests.All(q => q.State == QuestProgressState.InProgress && q.Progress < m.QuestDefinitions[q.QuestId - 1].RequiredProgress));
                Check($"{tag} 관계 2N, 순환 다음 두 대상",
                    r.Relations.Count == 2 * n &&
                    r.Relations.All(x => x.SourceId != x.TargetId && (x.TargetId == x.SourceId % n + 1 || x.TargetId == (x.SourceId + 1) % n + 1)));
                Check($"{tag} 파티 N/2, 최대 4인, 첫 멤버 Leader",
                    r.PartyMembers.Count == n / 2 && r.PartyMembers.Select(p => p.EntityId).Distinct().Count() == n / 2 &&
                    r.PartyMembers.GroupBy(p => p.PartyId).All(g => g.Count() <= 4 && g.Count(p => p.Role == PartyRole.Leader) == 1));
                var byEntity = r.Attributes.GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.ToList());
                Check($"{tag} 속성 엔티티당 8개, 키 1~4 = Integer/Real/Text/Boolean",
                    r.Attributes.Count == 8 * n && byEntity.Values.All(l => l.Count == 8 &&
                        l.Any(a => a.AttributeId == 1 && a.ValueType == AttributeValueType.Integer) &&
                        l.Any(a => a.AttributeId == 2 && a.ValueType == AttributeValueType.Real) &&
                        l.Any(a => a.AttributeId == 3 && a.ValueType == AttributeValueType.Text) &&
                        l.Any(a => a.AttributeId == 4 && a.ValueType == AttributeValueType.Boolean)));
                Check($"{tag} Monster/Boss만 예약 키 5(LootTable 1~100)",
                    r.Entities.All(e => byEntity[e.EntityId].Any(a => a.AttributeId == 5) == (e.EntityType == EntityType.Monster || e.EntityType == EntityType.Boss)) &&
                    r.Attributes.Where(a => a.AttributeId == 5).All(a => a.IntValue >= 1 && a.IntValue <= 100));
            }
        }

        foreach (var kv in s100)
        {
            var mf = kv.Value.Manifest;
            log.AppendLine($"    S100/{kv.Key.Item1}/{kv.Key.Item2}: Master {mf.LogicalRecordCounts.MasterTotal}, Runtime {mf.LogicalRecordCounts.RuntimeTotal}, " +
                           $"Inv {mf.DistributionSummary.InventoryTotal?.ToString() ?? "-"}, Equip {mf.DistributionSummary.EquipmentTotal?.ToString() ?? "-"}, " +
                           $"Hash {mf.CanonicalStateHash}, Id {mf.DatasetId}");
        }
    }

    // ---------------- 3. 누적·재현성 ----------------

    static void RunDeterminismAndAccumulation()
    {
        log.AppendLine("[Phase2] 3. 누적·재현성");
        var baseC3 = s100[(C3, Fixed)];

        // 독립 호출의 모든 필드 (해시와 별개로 리플렉션 덤프로 대조)
        var again = Gen(DataScale.S100, C3);
        Check("독립 생성 호출: 모든 모델 값 일치", Dump(again.DataSet) == Dump(baseC3.DataSet));
        Check("독립 생성 호출: 해시·DatasetId 일치",
            again.Manifest.CanonicalStateHash == baseC3.Manifest.CanonicalStateHash && again.Manifest.DatasetId == baseC3.Manifest.DatasetId);

        // 호출 순서 섞기: 다른 데이터셋을 먼저 생성한 뒤 다시 생성
        Gen(DataScale.S1K, C2, Weighted, 7);
        Gen(DataScale.S100, C1, Weighted, -5);
        Check("다른 데이터셋 생성 후에도 해시 일치",
            s100.All(kv => Gen(DataScale.S100, kv.Key.Item1, kv.Key.Item2).Manifest.CanonicalStateHash == kv.Value.Manifest.CanonicalStateHash));

        // 문화권 변경
        var original = CultureInfo.CurrentCulture;
        var originalUi = CultureInfo.CurrentUICulture;
        string trHash, arJson;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
            trHash = Gen(DataScale.S100, C3).Manifest.CanonicalStateHash;
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            arJson = Gen(DataScale.S100, C3).Manifest.ToJson();
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            CultureInfo.CurrentUICulture = originalUi;
        }
        Check("문화권(tr-TR, ar-SA) 변경 후 해시·Manifest JSON 일치",
            trHash == baseC3.Manifest.CanonicalStateHash && arJson == baseC3.Manifest.ToJson());
        Check("원래 문화권 복구", Equals(CultureInfo.CurrentCulture, original));

        // 다른 스레드
        var threaded = Task.Run(() => Gen(DataScale.S100, C3).Manifest.CanonicalStateHash).Result;
        Check("다른 스레드에서 해시 일치", threaded == baseC3.Manifest.CanonicalStateHash);

        // Seed 변경
        var seeds = new[] { 42, 43, 0, -1, int.MinValue };
        var bySeed = seeds.Select(s => Gen(DataScale.S100, C2, Fixed, s)).ToList();
        Check("Seed 42/43/0/-1/int.Min 모두 검증 통과", bySeed.All(x => CanonicalStateValidator.Validate(x.DataSet).Count == 0));
        Check("Seed 변경 시 내용 해시 변경", bySeed.Select(x => x.Manifest.CanonicalStateHash).Distinct().Count() == seeds.Length);
        Check("Seed 변경 시 DatasetId 변경", bySeed.Select(x => x.Manifest.DatasetId).Distinct().Count() == seeds.Length);
        Check("Seed 원래 32비트 값 기록", bySeed.Select(x => x.Manifest.DataSeed).SequenceEqual(seeds));

        // Complexity 누적: 하위 단계 투영(비활성 카운터만 1로 정규화)이 하위 생성 결과와 전체 필드 일치
        foreach (var d in new[] { Fixed, Weighted })
        {
            var h1 = s100[(C1, d)].Manifest.CanonicalStateHash;
            var h2 = s100[(C2, d)].Manifest.CanonicalStateHash;
            Check($"{d} C2 → C1 투영 = C1", Hash(Project(s100[(C2, d)].DataSet, C1)) == h1);
            Check($"{d} C3 → C1 투영 = C1", Hash(Project(s100[(C3, d)].DataSet, C1)) == h1);
            Check($"{d} C3 → C2 투영 = C2", Hash(Project(s100[(C3, d)].DataSet, C2)) == h2);
            Check($"{d} C3 → C2 투영 덤프 일치", Dump(Project(s100[(C3, d)].DataSet, C2)) == Dump(s100[(C2, d)].DataSet));
        }
        Check("C1은 분포와 무관하게 같은 상태 (DatasetId는 다름)",
            s100[(C1, Fixed)].Manifest.CanonicalStateHash == s100[(C1, Weighted)].Manifest.CanonicalStateHash &&
            s100[(C1, Fixed)].Manifest.DatasetId != s100[(C1, Weighted)].Manifest.DatasetId);

        // Scale 변경: 같은 Complexity의 Master 내용 동일
        foreach (var c in new[] { C1, C2, C3 })
        {
            var s1k = Gen(DataScale.S1K, c);
            Check($"{c} S100 vs S1K Master 동일", Hash(MasterOnly(s1k.DataSet)) == Hash(MasterOnly(s100[(c, Fixed)].DataSet)));
        }
    }

    /// <summary>하위 단계 투영. 비활성 키 공간 카운터만 1로 정규화한다.</summary>
    static CanonicalDataSet Project(CanonicalDataSet src, DataComplexity target)
    {
        var m = src.Master;
        var mi = new MasterDataInput();
        mi.CharacterDefinitions.AddRange(m.CharacterDefinitions);
        mi.ItemDefinitions.AddRange(m.ItemDefinitions);
        mi.ZoneDefinitions.AddRange(m.ZoneDefinitions);
        bool c2 = target >= C2;
        if (c2)
        {
            mi.ItemTags.AddRange(m.ItemTags);
            mi.StatusDefinitions.AddRange(m.StatusDefinitions);
            mi.EffectDefinitions.AddRange(m.EffectDefinitions);
            mi.ItemEffectLinks.AddRange(m.ItemEffectLinks);
        }
        var w = src.Runtime.World;
        var rt = new RuntimeData(new WorldState(w.CurrentTick, w.CurrentTurn, w.RandomState, w.NextEntityId,
            c2 ? w.NextInventoryInstanceId : 1, c2 ? w.NextStatusInstanceId : 1));
        rt.Entities.AddRange(src.Runtime.Entities);
        rt.Transforms.AddRange(src.Runtime.Transforms);
        if (c2)
        {
            rt.Inventory.AddRange(src.Runtime.Inventory);
            rt.Equipment.AddRange(src.Runtime.Equipment);
            rt.Statuses.AddRange(src.Runtime.Statuses);
        }
        return new CanonicalDataSet(target, new MasterData(mi), rt);
    }

    static CanonicalDataSet MasterOnly(CanonicalDataSet src) =>
        new CanonicalDataSet(src.Complexity, src.Master, new RuntimeData(new WorldState(0, 0, 0, 1, 1, 1)));

    // 모든 public 필드·프로퍼티를 목록 순서대로 정확한 문자열로 직렬화한다 (해시 구현과 독립된 대조용).
    static string Dump(CanonicalDataSet d)
    {
        var sb = new StringBuilder();
        sb.Append(d.Complexity).Append('\n');
        foreach (var list in new System.Collections.IEnumerable[]
        {
            d.Master.CharacterDefinitions, d.Master.ItemDefinitions, d.Master.ZoneDefinitions, d.Master.ItemTags,
            d.Master.StatusDefinitions, d.Master.EffectDefinitions, d.Master.ItemEffectLinks, d.Master.SkillDefinitions,
            d.Master.SkillEffectLinks, d.Master.QuestDefinitions, d.Master.QuestRewards, d.Master.LootTableEntries,
            d.Runtime.Entities, d.Runtime.Transforms, new[] { d.Runtime.World }, d.Runtime.Inventory, d.Runtime.Equipment,
            d.Runtime.Statuses, d.Runtime.Skills, d.Runtime.Quests, d.Runtime.Relations, d.Runtime.PartyMembers, d.Runtime.Attributes,
        })
        {
            foreach (var row in list)
            {
                var t = row.GetType();
                foreach (var fi in t.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(x => x.Name))
                    sb.Append(fi.Name).Append('=').Append(Fmt(fi.GetValue(row))).Append(',');
                foreach (var pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(x => x.Name))
                    sb.Append(pi.Name).Append('=').Append(Fmt(pi.GetValue(row))).Append(',');
                sb.Append('\n');
            }
            sb.Append("--\n");
        }
        return sb.ToString();
    }

    static string Fmt(object v) =>
        v == null ? "null"
        : v is float f ? f.ToString("R", CultureInfo.InvariantCulture)
        : v is double d ? d.ToString("R", CultureInfo.InvariantCulture)
        : v is string s ? "\"" + s + "\""
        : Convert.ToString(v, CultureInfo.InvariantCulture);

    // ---------------- 4. 해시 검출력 ----------------

    static void RunHashSensitivity()
    {
        log.AppendLine("[Phase2] 4. 해시 검출력");
        string baseHash = s100[(C3, Fixed)].Manifest.CanonicalStateHash;

        // 각 변경은 새로 생성한 S100/C3에 적용하고, 변경 후에도 유효한 상태인지 확인한다.
        (string hash, int issues) Mutate(Action<CanonicalDataSet> edit)
        {
            var ds = Gen(DataScale.S100, C3).DataSet;
            edit(ds);
            return (Hash(ds), CanonicalStateValidator.Validate(ds).Count);
        }

        void ExpectChanged(string name, Action<CanonicalDataSet> edit)
        {
            var (h, issues) = Mutate(edit);
            Check(name, h != baseHash && issues == 0, $"issues={issues}, same={h == baseHash}");
        }

        void ExpectSame(string name, Action<CanonicalDataSet> edit)
        {
            var (h, issues) = Mutate(edit);
            Check(name, h == baseHash && issues == 0, $"issues={issues}, same={h == baseHash}");
        }

        // 목록 순서
        {
            var src = Gen(DataScale.S100, C3).DataSet;
            var m = src.Master;
            var mi = new MasterDataInput();
            mi.CharacterDefinitions.AddRange(m.CharacterDefinitions.Reverse()); mi.ItemDefinitions.AddRange(m.ItemDefinitions.Reverse());
            mi.ZoneDefinitions.AddRange(m.ZoneDefinitions.Reverse()); mi.ItemTags.AddRange(m.ItemTags.Reverse());
            mi.StatusDefinitions.AddRange(m.StatusDefinitions.Reverse()); mi.EffectDefinitions.AddRange(m.EffectDefinitions.Reverse());
            mi.ItemEffectLinks.AddRange(m.ItemEffectLinks.Reverse()); mi.SkillDefinitions.AddRange(m.SkillDefinitions.Reverse());
            mi.SkillEffectLinks.AddRange(m.SkillEffectLinks.Reverse()); mi.QuestDefinitions.AddRange(m.QuestDefinitions.Reverse());
            mi.QuestRewards.AddRange(m.QuestRewards.Reverse()); mi.LootTableEntries.AddRange(m.LootTableEntries.Reverse());
            var r = src.Runtime;
            r.Entities.Reverse(); r.Transforms.Reverse(); r.Inventory.Reverse(); r.Equipment.Reverse(); r.Statuses.Reverse();
            r.Skills.Reverse(); r.Quests.Reverse(); r.Relations.Reverse(); r.PartyMembers.Reverse(); r.Attributes.Reverse();
            var reordered = new CanonicalDataSet(src.Complexity, new MasterData(mi), r);
            Check("모든 목록 역순 → 동일 해시", Hash(reordered) == baseHash);
        }

        ExpectChanged("스탯 값 변경 (Attack +1)", ds => ds.Runtime.Entities[0].Attack += 1);
        ExpectChanged("복합 키 변경 (EntityRelation 대상 교체)", ds =>
        {
            var rel = ds.Runtime.Relations.First(x => x.SourceId == 1 && x.TargetId == 3);
            ds.Runtime.Relations.Remove(rel);
            ds.Runtime.Relations.Add(new EntityRelation(1, 5, rel.RelationType));
        });
        ExpectChanged("Attribute 값 변경 (키 1 Integer +1)", ds => ds.Runtime.Attributes.First(a => a.EntityId == 1 && a.AttributeId == 1).IntValue += 1);
        ExpectChanged("Attribute 타입 변경 (Boolean → Integer, 슬롯 동일)", ds =>
        {
            var a = ds.Runtime.Attributes.First(x => x.EntityId == 1 && x.AttributeId == 4);
            a.ValueType = AttributeValueType.Integer;
        });
        ExpectChanged("WorldState RandomState 변경", ds => ds.Runtime.World.RandomState ^= 1UL);
        ExpectChanged("WorldState NextEntityId 변경", ds => ds.Runtime.World.NextEntityId += 1);
        ExpectChanged("WorldState NextStatusInstanceId 변경", ds => ds.Runtime.World.NextStatusInstanceId += 1);

        var zeroPos = Mutate(ds => ds.Runtime.Transforms[0].PosX = 0f).hash;
        var negZeroPos = Mutate(ds => ds.Runtime.Transforms[0].PosX = -0f).hash;
        var zeroReal = Mutate(ds => ds.Runtime.Attributes.First(a => a.EntityId == 1 && a.AttributeId == 2).RealValue = 0d).hash;
        var negZeroReal = Mutate(ds => ds.Runtime.Attributes.First(a => a.EntityId == 1 && a.AttributeId == 2).RealValue = -0d).hash;
        Check("float -0 = +0", zeroPos == negZeroPos);
        Check("double -0 = +0", zeroReal == negZeroReal);

        // 키 1 속성의 부재 vs Integer 0 vs Boolean false vs Text ""
        string SetKey1(AttributeValueType? type, string text) => Mutate(ds =>
        {
            var list = ds.Runtime.Attributes;
            list.RemoveAll(a => a.EntityId == 1 && a.AttributeId == 1);
            if (type.HasValue) list.Add(new EntityAttribute(1, 1, type.Value, 0L, 0d, text));
        }).hash;
        var variants = new[] { SetKey1(null, null), SetKey1(AttributeValueType.Integer, null), SetKey1(AttributeValueType.Boolean, null), SetKey1(AttributeValueType.Text, "") };
        Check("속성 부재·0·false·빈 문자열은 서로 다른 해시", variants.Distinct().Count() == 4);

        {
            var ds = Gen(DataScale.S100, C3).DataSet;
            var text = ds.Runtime.Attributes.First(a => a.EntityId == 1 && a.AttributeId == 3);
            text.TextValue = ((char)0xD800).ToString();
            ExpectThrows<EncoderFallbackException>("단독 상위 UTF-16 서로게이트는 해시 거부", () => Hash(ds));
            text.TextValue = ((char)0xDC00).ToString();
            ExpectThrows<EncoderFallbackException>("단독 하위 UTF-16 서로게이트는 해시 거부", () => Hash(ds));
            text.TextValue = ((char)0xFFFD).ToString();
            string replacementHash = Hash(ds);
            text.TextValue = char.ConvertFromUtf32(0x1F600);
            Check("유효한 대체 문자와 서로게이트 쌍은 서로 다른 해시", Hash(ds) != replacementHash);
        }

        {
            var ds = Gen(DataScale.S100, C2).DataSet;
            ds.Runtime.Entities.Add(ds.Runtime.Entities[0]);
            ExpectThrowsInline("중복 키 상태는 해시 거부", () => Hash(ds));
        }

        RegressionHash("S100/C2/FixedV1 기준 해시", s100[(C2, Fixed)].Manifest.CanonicalStateHash, ExpectedHashS100C2Fixed);
        RegressionHash("S100/C3/FixedV1 기준 해시", s100[(C3, Fixed)].Manifest.CanonicalStateHash, ExpectedHashS100C3Fixed);
    }

    static void ExpectThrowsInline(string name, Action action) => ExpectThrows<InvalidOperationException>(name, action);

    static void RegressionHash(string name, string actual, string expected)
    {
        if (string.IsNullOrEmpty(expected)) Check(name, false, $"기준 미확정, 실제 {actual}");
        else Check(name, actual == expected, $"기준 {expected}, 실제 {actual}");
    }

    // ---------------- 5. Manifest ----------------

    static void RunManifest()
    {
        log.AppendLine("[Phase2] 5. Manifest");
        string dir = Path.Combine(Path.GetTempPath(), "SQLiteMemoryEngine_Phase2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var key in new[] { (C1, Fixed), (C2, Weighted), (C3, Fixed) })
            {
                var mf = s100[key].Manifest;
                string path = Path.Combine(dir, mf.DatasetId + ".manifest.json");
                File.WriteAllText(path, mf.ToJson(), new UTF8Encoding(false));
                string json = File.ReadAllText(path, Encoding.UTF8);
                var back = DatasetManifest.FromJson(json);
                string tag = $"S100/{key.Item1}/{key.Item2}";

                Check($"{tag} JSON 왕복 재직렬화 동일", back.ToJson() == json);
                Check($"{tag} 입력 필드 왕복",
                    back.DatasetId == mf.DatasetId && back.SchemaVersion == 2 && back.GeneratorVersion == CanonicalDataGenerator.GeneratorVersion &&
                    back.DataSeed == 42 && back.RuntimeScale == "S100" && back.RuntimeEntityCount == 100 &&
                    back.Complexity == key.Item1.ToString() && back.MasterScale == "RuntimeDefaultV1" && back.DistributionProfile == key.Item2.ToString());
                Check($"{tag} 논리 건수·해시 형식 왕복",
                    back.LogicalRecordCounts.MasterTotal == mf.LogicalRecordCounts.MasterTotal &&
                    back.LogicalRecordCounts.RuntimeTotal == mf.LogicalRecordCounts.RuntimeTotal &&
                    back.LogicalRecordCounts.InventoryEntry == mf.LogicalRecordCounts.InventoryEntry &&
                    back.CanonicalStateHash == mf.CanonicalStateHash && back.CanonicalHashFormatVersion == 1 &&
                    Regex.IsMatch(back.CanonicalStateHash, "^[0-9a-f]{64}$"));
                Check($"{tag} 분포 왕복",
                    back.DistributionSummary.ItemRarity.Legendary == 100 &&
                    back.DistributionSummary.InventoryTotal == mf.DistributionSummary.InventoryTotal &&
                    (mf.DistributionSummary.InventoryOwnersByBucket == null
                        ? back.DistributionSummary.InventoryOwnersByBucket == null
                        : back.DistributionSummary.InventoryOwnersByBucket.Extreme == mf.DistributionSummary.InventoryOwnersByBucket.Extreme));
                Check($"{tag} 물리 필드 null",
                    back.Shape == null && back.Format == null && back.PhysicalRecordCounts == null && back.DataSourceSize == null &&
                    json.Contains("\"Shape\": null") && json.Contains("\"DataSourceSize\": null"));
            }

            var baseSpec = Spec(DataScale.S100, C2);
            string id = CanonicalDataGenerator.ComputeDatasetId(baseSpec);
            Check("DatasetId 형식 v2-<64 hex>", Regex.IsMatch(id, "^v2-[0-9a-f]{64}$"), id);
            Check("같은 요청 DatasetId 동일", CanonicalDataGenerator.ComputeDatasetId(Spec(DataScale.S100, C2)) == id && s100[(C2, Fixed)].Manifest.DatasetId == id);
            var ids = new[]
            {
                id,
                CanonicalDataGenerator.ComputeDatasetId(Spec(DataScale.S100, C2, Fixed, 43)),
                CanonicalDataGenerator.ComputeDatasetId(Spec(DataScale.S100, C3)),
                CanonicalDataGenerator.ComputeDatasetId(Spec(DataScale.S100, C2, Weighted)),
                CanonicalDataGenerator.ComputeDatasetId(Spec(DataScale.S1K, C2)),
            };
            Check("Seed·Complexity·분포·Scale 각각 DatasetId 변경", ids.Distinct().Count() == ids.Length);

            var fixedData = s100[(C2, Fixed)].DataSet;
            ExpectThrows<InvalidOperationException>("Manifest 요청 Scale 불일치 거부",
                () => CanonicalDataGenerator.CreateResult(fixedData, Spec(DataScale.S1K, C2)));
            ExpectThrows<InvalidOperationException>("Manifest 요청 Complexity 불일치 거부",
                () => CanonicalDataGenerator.CreateResult(fixedData, Spec(DataScale.S100, C3)));
            ExpectThrows<InvalidOperationException>("Manifest 요청 DataSeed 불일치 거부",
                () => CanonicalDataGenerator.CreateResult(fixedData, Spec(DataScale.S100, C2, Fixed, 43)));
            ExpectThrows<InvalidOperationException>("고정 인벤토리의 가중 분포 요청 거부",
                () => CanonicalDataGenerator.CreateResult(fixedData, Spec(DataScale.S100, C2, Weighted)));
            ExpectThrows<InvalidOperationException>("가중 인벤토리의 고정 분포 요청 거부",
                () => CanonicalDataGenerator.CreateResult(s100[(C2, Weighted)].DataSet, baseSpec));
            CheckSparseEntityIds();

            // 생성 실패: 검증을 통과하지 못하면 결과도 Manifest 파일도 남지 않는다.
            string failDir = Path.Combine(dir, "fail");
            Directory.CreateDirectory(failDir);
            CanonicalGenerationResult failed = null;
            try
            {
                var broken = Gen(DataScale.S100, C2).DataSet;
                broken.Runtime.Entities[0].CurrentHp = -1;
                failed = CanonicalDataGenerator.CreateResult(broken, baseSpec);
                File.WriteAllText(Path.Combine(failDir, failed.Manifest.DatasetId + ".manifest.json"), failed.Manifest.ToJson());
            }
            catch (InvalidOperationException ex)
            {
                Check("검증 실패 시 예외에 모델·규칙 포함", ex.Message.Contains("HpRange") && ex.Message.Contains(nameof(EntityState)), ex.Message);
            }
            Check("검증 실패 시 결과·Manifest 파일 없음", failed == null && Directory.GetFiles(failDir).Length == 0);
            try
            {
                failed = CanonicalDataGenerator.Generate(Spec((DataScale)1_000_000, C2));
                File.WriteAllText(Path.Combine(failDir, "x.manifest.json"), failed.Manifest.ToJson());
            }
            catch (ArgumentException) { }
            Check("잘못된 입력 시 결과·Manifest 파일 없음", failed == null && Directory.GetFiles(failDir).Length == 0);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
        Check("임시 Manifest 폴더 정리", !Directory.Exists(dir));
    }

    static void CheckSparseEntityIds()
    {
        var original = s100[(C2, Weighted)];
        var source = original.DataSet.Runtime;
        var world = source.World;
        int Remap(int entityId) => entityId * 10 + 1000;
        var sparse = new RuntimeData(new WorldState(world.CurrentTick, world.CurrentTurn, world.RandomState,
            Remap(world.NextEntityId - 1) + 1, world.NextInventoryInstanceId, world.NextStatusInstanceId));
        sparse.Entities.AddRange(source.Entities.Select(e => new EntityState(Remap(e.EntityId), e.DefinitionId,
            e.EntityType, e.Level, e.CurrentHp, e.MaxHp, e.CurrentMp, e.MaxMp, e.Attack, e.Defense, e.IsAlive)));
        sparse.Transforms.AddRange(source.Transforms.Select(t =>
            new TransformState(Remap(t.EntityId), t.ZoneId, t.PosX, t.PosY, t.PosZ)));
        sparse.Inventory.AddRange(source.Inventory.Select(i =>
            new InventoryEntry(i.InstanceId, Remap(i.OwnerId), i.ItemId, i.Quantity, i.Durability)));
        sparse.Equipment.AddRange(source.Equipment.Select(e =>
            new EquipmentState(Remap(e.EntityId), e.SlotType, e.InstanceId)));
        sparse.Statuses.AddRange(source.Statuses.Select(s =>
            new StatusInstance(s.InstanceId, Remap(s.EntityId), s.StatusId, s.Stacks, s.RemainingTicks)));

        var data = new CanonicalDataSet(C2, original.DataSet.Master, sparse);
        var spec = Spec(DataScale.S100, C2, Weighted);
        var manifest = CanonicalDataGenerator.CreateResult(data, spec).Manifest;
        var summary = manifest.DistributionSummary;
        var buckets = summary.InventoryOwnersByBucket;
        Check("비연속 Entity ID: 빈 인벤토리 포함 소유자 구간 10/40/40/9/1",
            buckets.Empty == 10 && buckets.Small == 40 && buckets.Normal == 40 && buckets.Large == 9 && buckets.Extreme == 1);
        Check("비연속 Entity ID: 실제 건수와 요청 ID 유지, 상태 해시 변경",
            manifest.LogicalRecordCounts.EntityState == 100 &&
            summary.InventoryTotal == original.Manifest.DistributionSummary.InventoryTotal &&
            summary.EquipmentTotal == original.Manifest.DistributionSummary.EquipmentTotal &&
            manifest.DatasetId == original.Manifest.DatasetId && manifest.CanonicalStateHash != original.Manifest.CanonicalStateHash);
    }

    // ---------------- 6. 대표 부하 ----------------

    static void RunLoad()
    {
        log.AppendLine("[Phase2] 6. 대표 부하");
        var sw = Stopwatch.StartNew();
        var s1k = Gen(DataScale.S1K, C1);
        Check("S1K/C1 Entity 1,000, Runtime 2,001, Master 5,600",
            s1k.DataSet.Runtime.Entities.Count == 1000 && s1k.Manifest.LogicalRecordCounts.RuntimeTotal == 2001 && s1k.Manifest.LogicalRecordCounts.MasterTotal == 5600);
        log.AppendLine($"    S1K/C1: {sw.ElapsedMilliseconds} ms, Hash {s1k.Manifest.CanonicalStateHash}");

        sw.Restart();
        var s100k = Gen(DataScale.S100K, C1);
        var c = s100k.Manifest.LogicalRecordCounts;
        Check("S100K/C1 Entity 100,000, Runtime 200,001, NextEntityId 100,001",
            c.EntityState == 100000 && c.TransformState == 100000 && c.RuntimeTotal == 200001 && s100k.DataSet.Runtime.World.NextEntityId == 100001);
        log.AppendLine($"    S100K/C1: {sw.ElapsedMilliseconds} ms, Hash {s100k.Manifest.CanonicalStateHash}");
        s100k = null;

        sw.Restart();
        var first = Gen(DataScale.S10K, C2);
        long firstMs = sw.ElapsedMilliseconds;
        string firstHash = first.Manifest.CanonicalStateHash, firstId = first.Manifest.DatasetId, firstJson = first.Manifest.ToJson();
        var fc = first.Manifest.LogicalRecordCounts;
        Check("S10K/C2 FixedV1 Runtime 190,001 (Inv 120,000, Equip 20,000, Status 30,000)",
            fc.RuntimeTotal == 190001 && fc.InventoryEntry == 120000 && fc.EquipmentState == 20000 && fc.StatusInstance == 30000 && fc.MasterTotal == 13500);
        first = null;
        GC.Collect();

        sw.Restart();
        var second = Gen(DataScale.S10K, C2);
        long secondMs = sw.ElapsedMilliseconds;
        Check("S10K/C2 처음부터 두 번 생성: 해시·DatasetId·Manifest 일치",
            second.Manifest.CanonicalStateHash == firstHash && second.Manifest.DatasetId == firstId && second.Manifest.ToJson() == firstJson);
        log.AppendLine($"    S10K/C2/FixedV1: {firstMs} ms / {secondMs} ms, Master {fc.MasterTotal}, Runtime {fc.RuntimeTotal}, Hash {firstHash}, Id {firstId}");
        log.AppendLine("    S100K/C3 대규모 선택 부하: 미실행");
    }
}
