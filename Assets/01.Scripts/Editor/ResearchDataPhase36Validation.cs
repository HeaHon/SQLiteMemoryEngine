using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 3.6 V2 데이터셋 생성 도구 검증. 144개 계획은 파일 I/O 없이, 실제 발행은 S100/C2 × 두 분포 × 여섯 저장 쌍(12개)만 임시 루트에서 수행한다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase36Validation.RunPhase36 -logFile <log>
/// </summary>
public static class ResearchDataPhase36Validation
{
    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const V2StorageFormat Sql = V2StorageFormat.SQLite, Lite = V2StorageFormat.LiteDB;
    const DataShape Rel = DataShape.Relational, Doc = DataShape.Document, Sparse = DataShape.Sparse;

    static readonly Dictionary<DistributionProfile, string> C2Hash = new Dictionary<DistributionProfile, string>
    {
        [Fixed] = "43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc",
        [Weighted] = "254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787",
    };
    // 물리 건수 합계: Relational·Sparse(SQLite EAV 0행 포함, LiteDB 23컬렉션) = M+R+1, Document = Master + Entity + 2
    static readonly Dictionary<(DistributionProfile, DataShape), long> C2Physical = new Dictionary<(DistributionProfile, DataShape), long>
    {
        [(Fixed, Rel)] = 15402, [(Fixed, Sparse)] = 15402, [(Fixed, Doc)] = 13602,
        [(Weighted, Rel)] = 15259, [(Weighted, Sparse)] = 15259, [(Weighted, Doc)] = 13602,
    };

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string tempRoot;

    public static void RunPhase36()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME36_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3.6] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunPlan();
            RunWindowState();
            string gen = RunGenerateAndReuse();
            if (gen != null)
            {
                RunVerifyOnly(gen);
                RunConflicts(gen);
            }
            RunRace();
            RunCancellation();
            RunGroupFailure();
            log.AppendLine($"[Phase3.6] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.6] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3.6] 임시 폴더 정리 실패: " + ex.Message); }
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 공통 ----------------

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static string NewRoot(string label)
    {
        var dir = Path.Combine(tempRoot, label + "_" + Guid.NewGuid().ToString("N").Substring(0, 4));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>파일 상대 경로 → SHA-256, 디렉터리 목록 포함 (생성·변경 감지).</summary>
    static Dictionary<string, string> Snapshot(string root)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        using (var sha = SHA256.Create())
        {
            foreach (var d in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                map["dir:" + Path.GetRelativePath(root, d)] = "";
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                map[Path.GetRelativePath(root, f)] = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(f))).Replace("-", "");
        }
        return map;
    }

    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
    static bool Contains(Dictionary<string, string> before, Dictionary<string, string> after) => before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value);
    static bool NoStaging(string root) => !Directory.Exists(root) || !Directory.GetDirectories(root, V2DatasetPath.StagingPrefix + "*", SearchOption.AllDirectories).Any();

    static V2DBGenerator.SelectionAxes C2Selection(params DistributionProfile[] d) => new V2DBGenerator.SelectionAxes
    {
        Stores = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All),
        Scales = new[] { DataScale.S100 },
        Complexities = new[] { C2 },
        Distributions = d.Length == 0 ? new[] { Fixed, Weighted } : d,
    };

    static V2Plan C2Plan(string root, params DistributionProfile[] d) => V2DBGenerator.Plan(root, C2Selection(d), 42);

    /// <summary>Canonical 생성 호출 수를 세는 생성기.</summary>
    sealed class CountingGenerator
    {
        public int Calls;
        public CanonicalGenerationResult Last;
        public Action<CanonicalDataSpec> After;
        public CanonicalGenerationResult Generate(CanonicalDataSpec spec)
        {
            Calls++;
            Last = CanonicalDataGenerator.Generate(spec);
            After?.Invoke(spec);
            return Last;
        }
    }

    sealed class ProgressLog
    {
        public readonly List<int> Completed = new List<int>();
        public int Total = -1;
        public void On(V2RunProgress p) { Completed.Add(p.Completed); Total = p.Total; }
        public bool Monotonic(int total) => Completed.Zip(Completed.Skip(1), (a, b) => a <= b).All(x => x) && Completed.All(c => c >= 0 && c <= total) && Total == total;
    }

    static string Statuses(V2RunResult r) => string.Join(", ", Enum.GetValues(typeof(V2ItemStatus)).Cast<V2ItemStatus>().Where(s => r.Count(s) > 0).Select(s => $"{s} {r.Count(s)}"));

    static bool SumOk(V2RunResult r, V2Plan plan) =>
        r.Items.Count == plan.Count && r.Items.Select(i => i.Item).Distinct().Count() == plan.Count && r.Total == plan.Count;

    static V2ItemResult Of(V2RunResult r, DistributionProfile d, V2StorageFormat f, DataShape s) =>
        r.Items.Single(i => i.Item.Spec.Distribution == d && i.Item.Format == f && i.Item.Shape == s);

    // ---------------- 1. 계획 (파일 I/O 없음) ----------------

    static void RunPlan()
    {
        log.AppendLine("[Phase3.6] 1. 계획 (디스크 쓰기 없음)");
        string root = Path.Combine(tempRoot, "plan_never_created");
        var all = V2DatasetPlanner.All(root, 42);
        var items = all.Items.ToList();
        Check("전체 계획 144개 = 2 Format × 3 Shape × 4 Scale × 3 Complexity × 2 Distribution", items.Count == 144 && all.Count == 144);
        Check("최종 경로 144개 고유", items.Select(i => i.Directory).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 144);
        Check("논리 요청 24개, DatasetId 24개 고유", all.Groups.Count == 24 && items.Select(i => i.DatasetId).Distinct().Count() == 24);
        Check("요청별 여섯 저장 쌍, 같은 DatasetId 공유",
            all.Groups.All(g => g.Items.Count == 6 && g.Items.Select(i => (i.Format, i.Shape)).Distinct().Count() == 6 && g.Items.All(i => i.DatasetId == g.DatasetId)));
        Check("축별 집계: Scale당 36, Format당 72, Distribution당 72, Shape당 48, Complexity당 48",
            items.GroupBy(i => i.Spec.RuntimeScale).All(g => g.Count() == 36) && items.GroupBy(i => i.Format).All(g => g.Count() == 72) &&
            items.GroupBy(i => i.Spec.Distribution).All(g => g.Count() == 72) && items.GroupBy(i => i.Shape).All(g => g.Count() == 48) &&
            items.GroupBy(i => i.Spec.Complexity).All(g => g.Count() == 48));
        Check("DatasetId = ComputeDatasetId(spec), MasterProfile RuntimeDefaultV1, Seed 42",
            all.Groups.All(g => g.DatasetId == CanonicalDataGenerator.ComputeDatasetId(g.Spec) && g.Spec.MasterProfile == MasterProfile.RuntimeDefaultV1 && g.Spec.DataSeed == 42));
        Check("경로 = <root>/V2/<Format>/<Shape>/<Scale>/<DatasetId>",
            items.All(i => i.Directory == V2DatasetPath.ArtifactDirectory(root, i.Format, i.Shape, i.Spec.RuntimeScale.ToString(), i.DatasetId) &&
                i.Directory.EndsWith(Path.Combine("V2", i.Format.ToString(), i.Shape.ToString(), i.Spec.RuntimeScale.ToString(), i.DatasetId))));
        var c1 = all.Groups.Where(g => g.Spec.RuntimeScale == DataScale.S100 && g.Spec.Complexity == C1).ToList();
        Check("C1 FixedV1·WeightedV1: DatasetId·경로 서로 다름",
            c1.Count == 2 && c1[0].DatasetId != c1[1].DatasetId && c1[0].Items.Select(i => i.Directory).Intersect(c1[1].Items.Select(i => i.Directory)).Count() == 0);

        (int, int, int, int, int) Key(V2PlanItem i) => ((int)i.Spec.RuntimeScale, (int)i.Spec.Complexity, (int)i.Spec.Distribution, (int)i.Format, (int)i.Shape);
        Check("결정론적 순서: Scale → Complexity → Distribution → Format(SQLite→LiteDB) → Shape(Rel→Doc→Sparse)",
            items.Zip(items.Skip(1), (a, b) => Key(a).CompareTo(Key(b)) < 0).All(x => x) &&
            items.Select(i => i.Directory).SequenceEqual(V2DatasetPlanner.All(root, 42).Items.Select(i => i.Directory)));
        Check("첫 여섯 항목 S100/C1/FixedV1의 SQLite Rel·Doc·Sparse → LiteDB Rel·Doc·Sparse",
            items.Take(6).Select(i => (i.Format, i.Shape)).SequenceEqual(new[] { (Sql, Rel), (Sql, Doc), (Sql, Sparse), (Lite, Rel), (Lite, Doc), (Lite, Sparse) }) &&
            items.Take(6).All(i => i.Spec.RuntimeScale == DataScale.S100 && i.Spec.Complexity == C1 && i.Spec.Distribution == Fixed));

        var seven = V2DatasetPlanner.All(root, 7);
        Check("사용자 시드 7: 144개, DatasetId 24개 모두 Seed 42와 다름, 경로 중복 없음",
            seven.Count == 144 && seven.Groups.All(g => g.Spec.DataSeed == 7) &&
            !seven.Items.Select(i => i.DatasetId).Intersect(items.Select(i => i.DatasetId)).Any() &&
            !seven.Items.Select(i => i.Directory).Intersect(items.Select(i => i.Directory)).Any());

        // 화면 건수와 계획 건수가 같은 로직
        var cases = new (string Name, V2DBGenerator.Formats F, V2DBGenerator.Shapes S, TargetScale Sc, TargetComplexity C, V2DBGenerator.Distributions D, int Expected)[]
        {
            ("전 축 All", V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All, TargetScale.All, TargetComplexity.All, V2DBGenerator.Distributions.All, 144),
            ("SQLite + Sparse / S100 / C2 / 두 분포", V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Sparse, TargetScale.S100, TargetComplexity.C2_Mid, V2DBGenerator.Distributions.All, 2),
            ("LiteDB 전체 Shape / S100·S1K / C1·C3 / FixedV1", V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.All, TargetScale.S100 | TargetScale.S1K, TargetComplexity.C1_Low | TargetComplexity.C3_High, V2DBGenerator.Distributions.FixedV1, 12),
            ("기본 창 선택 (All / S100·S1K / All / FixedV1)", V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All, TargetScale.S100 | TargetScale.S1K, TargetComplexity.All, V2DBGenerator.Distributions.FixedV1, 36),
            ("분포 축 비어 있음", V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All, TargetScale.All, TargetComplexity.All, V2DBGenerator.Distributions.None, 0),
            ("Scale 축 비어 있음", V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All, TargetScale.None, TargetComplexity.All, V2DBGenerator.Distributions.All, 0),
            ("Format 축 비어 있음", V2DBGenerator.Formats.None, V2DBGenerator.Shapes.All, TargetScale.All, TargetComplexity.All, V2DBGenerator.Distributions.All, 0),
        };
        foreach (var c in cases)
        {
            var sel = V2DBGenerator.SelectAxes(c.F, c.S, c.Sc, c.C, c.D);
            int count = V2DBGenerator.CountSelected(sel);
            var plan = V2DBGenerator.Plan(root, sel, 42);
            Check($"선택 '{c.Name}': 화면 건수 = 계획 건수 = {c.Expected}", count == c.Expected && plan.Count == c.Expected, $"{count}/{plan.Count}");
        }
        Check("Generate All 계획 = 전 축 계획 (선택과 무관)", V2DBGenerator.Plan(root, V2DBGenerator.AllSelection(), 42).Items.Select(i => i.Directory).SequenceEqual(items.Select(i => i.Directory)));
        Check("계획은 출력 루트를 만들지 않음", !Directory.Exists(root));
    }

    // ---------------- 2. 창 상태 ----------------

    static void RunWindowState()
    {
        log.AppendLine("[Phase3.6] 2. Editor 창 상태 (선택 보존·분포 설정 이전)");
        V2DBGenerator w = null;
        try
        {
            w = ScriptableObject.CreateInstance<V2DBGenerator>();
            var so = new SerializedObject(w);
            Check("새 창 기본 분포 = FixedV1 (이전 완료 표시)", so.FindProperty("_distributions").intValue == (int)V2DBGenerator.Distributions.FixedV1 && so.FindProperty("_distributionsMigrated").boolValue);
            so.FindProperty("_distribution").intValue = (int)Weighted;
            so.FindProperty("_distributionsMigrated").boolValue = false;
            so.FindProperty("_distributions").intValue = 0;
            so.FindProperty("_scales").intValue = (int)TargetScale.S10K;
            so.ApplyModifiedPropertiesWithoutUndo();
            typeof(V2DBGenerator).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(w, null);
            so.Update();
            Check("이전 단일 분포 설정 WeightedV1 → 다중 선택 WeightedV1로 보존", so.FindProperty("_distributions").intValue == (int)V2DBGenerator.Distributions.WeightedV1);
            var before = so.FindProperty("_scales").intValue;
            var allPlan = V2DBGenerator.Plan(Path.Combine(tempRoot, "never2"), V2DBGenerator.AllSelection(), 42);
            so.Update();
            Check("Generate All 계획 후 창 선택 상태 그대로 (Scale S10K)", allPlan.Count == 144 && so.FindProperty("_scales").intValue == before && before == (int)TargetScale.S10K);
            Check("실행 중 아님 (중복 시작 보호 상태 초기값)", !V2DBGenerator.IsRunning);
        }
        catch (Exception ex) { Check("Editor 창 인스턴스 검사", false, ex.Message); }
        finally { if (w != null) UnityEngine.Object.DestroyImmediate(w); }
    }

    // ---------------- 3. 생성과 재사용 ----------------

    static string RunGenerateAndReuse()
    {
        log.AppendLine("[Phase3.6] 3. 생성과 재사용 (S100/C2 × FixedV1·WeightedV1 × 여섯 저장 쌍 = 12)");
        string root = NewRoot("gen");
        var plan = C2Plan(root);
        Check("부분 계획 12개, DatasetId 2개", plan.Count == 12 && plan.Items.Select(i => i.DatasetId).Distinct().Count() == 2);
        var gen = new CountingGenerator();
        var progress = new ProgressLog();
        var r = V2DatasetRunner.Run(plan, false, CancellationToken.None, progress.On, gen.Generate);
        Check("1차 실행: 12개 Created", r.Count(V2ItemStatus.Created) == 12 && SumOk(r, plan), Statuses(r));
        Check("논리 요청당 Canonical 생성 1회 (2회)", gen.Calls == 2, $"{gen.Calls}");
        Check("진행 수 단조 증가·대상 수 이하·최종 12", progress.Monotonic(12) && progress.Completed.Last() == 12);
        foreach (var x in r.Items)
        {
            var d = x.Item.Spec.Distribution;
            V2Artifact again = null;
            bool reopened = !Throws(() => again = V2DatasetBuilder.VerifyPublished(x.Item.Directory, x.Item.Format, x.Item.Shape), out var err);
            Check($"{d} {x.Item.Format}×{x.Item.Shape}: 재개방 해시 {C2Hash[d].Substring(0, 8)}… · 물리 {C2Physical[(d, x.Item.Shape)]} · DatasetId",
                reopened && x.Hash == C2Hash[d] && again.RestoredHash == C2Hash[d] && x.PhysicalTotal == C2Physical[(d, x.Item.Shape)] &&
                again.Manifest.DatasetId == x.Item.DatasetId && x.Size == new FileInfo(again.DbPath).Length, err?.Message ?? $"{x.Hash} {x.PhysicalTotal}");
            log.AppendLine($"    {d} {x.Item.Format}×{x.Item.Shape}: {x.Status}, Id {x.Item.DatasetId.Substring(0, 11)}…, 해시 {x.Hash}, 물리 {x.PhysicalTotal}, 크기 {x.Size:N0} B");
        }
        var snap = Snapshot(root);
        Check("발행 디렉터리마다 DB·Manifest 2개, staging 없음",
            r.Items.All(x => Directory.GetFileSystemEntries(x.Item.Directory).Length == 2) && NoStaging(root));

        gen.Calls = 0;
        var reopenSteps = new List<V2RunProgress>();
        var r2 = V2DatasetRunner.Run(plan, false, CancellationToken.None, reopenSteps.Add, gen.Generate);
        Check("2차 실행: 12개 Reused, 같은 해시", r2.Count(V2ItemStatus.Reused) == 12 && SumOk(r2, plan) && r2.Items.All(x => x.Hash == C2Hash[x.Item.Spec.Distribution]), Statuses(r2));
        Check("2차 실행 Canonical 생성 2회", gen.Calls == 2, $"{gen.Calls}");
        Check("2차 실행 후 경로·SHA-256 동일", Same(snap, Snapshot(root)));
        var expectedSteps = plan.Items.Select((item, index) => (item.Label, index));
        Check("재사용: 기존 파일을 열기 전에 현재 조합·재개방 단계·완료 수를 표시",
            reopenSteps.Where(p => p.Step == V2DatasetRunner.ExistingReadBackStep).Select(p => (p.Current, p.Completed)).SequenceEqual(expectedSteps));

        // 작업자 스레드에서 같은 실행기 (Editor 창과 같은 방식)
        reopenSteps.Clear();
        V2RunResult r3 = null;
        bool ok = !Throws(() => r3 = Task.Run(() => V2DatasetRunner.Run(plan, true, CancellationToken.None, reopenSteps.Add)).Result, out var te);
        Check("작업자 스레드 Verify Existing: 12개 Verified", ok && r3.Count(V2ItemStatus.Verified) == 12 && SumOk(r3, plan), te?.ToString() ?? Statuses(r3));
        Check("Verify Existing 후 경로·SHA-256 동일", Same(snap, Snapshot(root)));
        Check("Verify Existing: 기존 파일을 열기 전에 현재 조합·재개방 단계·완료 수를 표시",
            reopenSteps.Where(p => p.Step == V2DatasetRunner.ExistingReadBackStep).Select(p => (p.Current, p.Completed)).SequenceEqual(expectedSteps));
        return r.Count(V2ItemStatus.Created) == 12 ? root : null;
    }

    static bool Throws(Action action, out Exception error)
    {
        try { action(); error = null; return false; }
        catch (Exception ex) { error = ex; return true; }
    }

    // ---------------- 4. 검증 전용 ----------------

    static void CopyTree(string src, string dst)
    {
        foreach (var d in Directory.GetDirectories(src, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories)) File.Copy(f, Path.Combine(dst, Path.GetRelativePath(src, f)));
    }

    /// <summary>같은 spec에서 유효한 값 하나(첫 Entity HP)를 바꾼 Canonical로 만든 묶음. 파일 내부는 일관돼 VerifyPublished는 통과한다.</summary>
    static string BuildAltered(V2PlanItem item)
    {
        var res = CanonicalDataGenerator.Generate(item.Spec);
        var e = res.DataSet.Runtime.Entities.OrderBy(x => x.EntityId).First(x => x.CurrentHp > 1);
        e.CurrentHp -= 1;
        var altered = CanonicalDataGenerator.CreateResult(res.DataSet, item.Spec);
        string root = NewRoot("alt");
        return V2DatasetBuilder.Build(altered, item.Spec, item.Format, item.Shape, root).Directory;
    }

    static void ReplaceDir(string target, string source)
    {
        Directory.Delete(target, true);
        Directory.CreateDirectory(target);
        foreach (var f in Directory.GetFiles(source)) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
    }

    static void RunVerifyOnly(string gen)
    {
        log.AppendLine("[Phase3.6] 4. 검증 전용 (Verify Existing)");
        // 빈 출력 루트
        string empty = Path.Combine(tempRoot, "empty_root");
        var counting = new CountingGenerator();
        var re = V2DatasetRunner.Run(C2Plan(empty), true, CancellationToken.None, null, counting.Generate);
        Check("빈 출력 루트: 12개 Missing, Canonical 생성 0회, 루트 디렉터리 생성 안 함",
            re.Count(V2ItemStatus.Missing) == 12 && counting.Calls == 0 && !Directory.Exists(empty), Statuses(re));

        // 정상·누락·점유·손상·잘못된 요청·해시 불일치·빈 디렉터리
        string mix = NewRoot("mix");
        CopyTree(gen, mix);
        var plan = C2Plan(mix);
        V2PlanItem P(DistributionProfile d, V2StorageFormat f, DataShape s) => plan.Items.Single(i => i.Spec.Distribution == d && i.Format == f && i.Shape == s);
        var missing = P(Fixed, Sql, Doc);
        var occupied = P(Fixed, Lite, Rel);
        var corrupt = P(Fixed, Sql, Sparse);
        var wrongReq = P(Weighted, Lite, Doc);
        var altered = P(Fixed, Sql, Rel);
        var emptyDir = P(Weighted, Sql, Rel);
        try
        {
            Directory.Delete(missing.Directory, true);
            Directory.Delete(occupied.Directory, true);
            File.WriteAllText(occupied.Directory, "occupied");
            string db = Directory.GetFiles(corrupt.Directory, "*.db").Single();
            var bytes = File.ReadAllBytes(db);
            for (int i = 0; i < 4096; i++) bytes[bytes.Length / 2 + i] ^= 0x5A;
            File.WriteAllBytes(db, bytes);
            string mf = Directory.GetFiles(wrongReq.Directory, "*.manifest.json").Single();
            var m = DatasetManifest.FromJson(File.ReadAllText(mf));
            m.DataSeed = 43;
            File.WriteAllText(mf, m.ToJson(), new UTF8Encoding(false));
            string alt = BuildAltered(altered);
            V2DatasetBuilder.VerifyPublished(alt, altered.Format, altered.Shape); // 파일 자체는 일관됨
            ReplaceDir(altered.Directory, alt);
            Directory.Delete(emptyDir.Directory, true);
            Directory.CreateDirectory(emptyDir.Directory);
        }
        catch (Exception ex) { Check("검증 전용 fixture 준비", false, ex.ToString()); return; }
        Check("값 하나를 바꾼 묶음은 VerifyPublished 자체는 통과", !Throws(() => V2DatasetBuilder.VerifyPublished(altered.Directory, altered.Format, altered.Shape), out var ae), ae?.Message);

        var before = Snapshot(mix);
        var rv = V2DatasetRunner.Run(plan, true, CancellationToken.None);
        V2ItemResult R(V2PlanItem i) => rv.Items.Single(x => x.Item == i);
        Check("Verify Existing 합계 12: Verified 6 · Missing 1 · Conflict 1 · Failed 4", SumOk(rv, plan) &&
            rv.Count(V2ItemStatus.Verified) == 6 && rv.Count(V2ItemStatus.Missing) == 1 && rv.Count(V2ItemStatus.Conflict) == 1 && rv.Count(V2ItemStatus.Failed) == 4, Statuses(rv));
        Check("누락 → Missing", R(missing).Status == V2ItemStatus.Missing);
        Check("파일이 경로 점유 → Conflict", R(occupied).Status == V2ItemStatus.Conflict, R(occupied).Message);
        foreach (var (name, item) in new[] { ("손상 DB", corrupt), ("Manifest 요청 DataSeed 43", wrongReq), ("유효 값 변경 묶음 (해시 불일치)", altered), ("빈 디렉터리 (검증 불가)", emptyDir) })
        {
            var x = R(item);
            Check($"{name} → Failed ({x.Stage})", x.Status == V2ItemStatus.Failed, x.Message);
            if (x.Status == V2ItemStatus.Failed) log.AppendLine($"      ↳ {x.Stage}: {Short(x.Message)}");
        }
        Check("해시 불일치는 Hash 단계에서 거부", R(altered).Stage == V2BuildStage.Hash);
        Check("Verify Existing은 디렉터리·DB·Manifest·staging을 만들거나 바꾸지 않음", Same(before, Snapshot(mix)));

        // 같은 루트에 생성 실행: 누락만 생성, 나머지 비정상은 Conflict로 보존
        var rg = V2DatasetRunner.Run(plan, false, CancellationToken.None);
        V2ItemResult G(V2PlanItem i) => rg.Items.Single(x => x.Item == i);
        Check("생성 실행: 누락 1개 Created, 정상 6개 Reused, 비정상 5개 Conflict", SumOk(rg, plan) &&
            G(missing).Status == V2ItemStatus.Created && rg.Count(V2ItemStatus.Reused) == 6 && rg.Count(V2ItemStatus.Conflict) == 5 &&
            new[] { occupied, corrupt, wrongReq, altered, emptyDir }.All(i => G(i).Status == V2ItemStatus.Conflict), Statuses(rg));
        var after = Snapshot(mix);
        Check("생성 실행 후 기존 파일(손상·점유·불일치 포함) SHA-256 보존, 새 묶음만 추가, staging 없음",
            Contains(before, after) && after.Keys.Except(before.Keys).All(k => k.Contains(missing.DatasetId) && k.Contains(Path.Combine("SQLite", "Document"))) && NoStaging(mix));
    }

    static string Short(string s, int n = 150) => s == null ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…").Replace('\n', ' ');

    // ---------------- 5. 충돌 (생성 루트 복제본) ----------------

    static void RunConflicts(string gen)
    {
        log.AppendLine("[Phase3.6] 5. 충돌 보호 (참조·버전 불일치 복제본)");
        string root = NewRoot("cf");
        CopyTree(gen, root);
        var plan = C2Plan(root);
        var refItem = plan.Items.Single(i => i.Spec.Distribution == Fixed && i.Format == Lite && i.Shape == Sparse);
        var verItem = plan.Items.Single(i => i.Spec.Distribution == Weighted && i.Format == Sql && i.Shape == Sparse);
        try
        {
            // 참조 불일치: LiteDB Sparse Entity의 definition_id를 없는 값으로
            string db = Directory.GetFiles(refItem.Directory, "*.db").Single();
            using (var l = new LiteDB.LiteDatabase(new LiteDB.ConnectionString { Filename = db, Connection = LiteDB.ConnectionType.Direct }))
            {
                var coll = l.GetCollection("v2_entity_state");
                var d = coll.FindAll().First();
                d["definition_id"] = 999999;
                coll.Update(d);
                l.Checkpoint();
            }
            var m = DatasetManifest.FromJson(File.ReadAllText(Directory.GetFiles(refItem.Directory, "*.manifest.json").Single()));
            m.DataSourceSize = new FileInfo(db).Length;
            File.WriteAllText(Directory.GetFiles(refItem.Directory, "*.manifest.json").Single(), m.ToJson(), new UTF8Encoding(false));
            // 버전 불일치: Manifest StorageSchemaVersion 2
            string mf = Directory.GetFiles(verItem.Directory, "*.manifest.json").Single();
            var vm = DatasetManifest.FromJson(File.ReadAllText(mf));
            vm.StorageSchemaVersion = 2;
            File.WriteAllText(mf, vm.ToJson(), new UTF8Encoding(false));
        }
        catch (Exception ex) { Check("충돌 fixture 준비", false, ex.ToString()); return; }
        var before = Snapshot(root);
        var r = V2DatasetRunner.Run(plan, false, CancellationToken.None);
        var rr = r.Items.Single(x => x.Item == refItem);
        var rv = r.Items.Single(x => x.Item == verItem);
        Check("참조 불일치 묶음 → Conflict (자동 교체 없음)", rr.Status == V2ItemStatus.Conflict, $"{rr.Status} {rr.Stage} {rr.Message}");
        log.AppendLine($"      ↳ {rr.Stage}: {Short(rr.Message)}");
        Check("버전 불일치 묶음 → Conflict (Manifest)", rv.Status == V2ItemStatus.Conflict && rv.Stage == V2BuildStage.Manifest, $"{rv.Status} {rv.Stage} {rv.Message}");
        log.AppendLine($"      ↳ {rv.Stage}: {Short(rv.Message)}");
        Check("나머지 10개 Reused, 파일 전부 SHA-256 보존", r.Count(V2ItemStatus.Reused) == 10 && SumOk(r, plan) && Same(before, Snapshot(root)), Statuses(r));
    }

    // ---------------- 6. 최종 이동 경쟁 ----------------

    static void RunRace()
    {
        log.AppendLine("[Phase3.6] 6. 최종 이동 경쟁 (Publish 콜백에서 다른 쓰기가 먼저 발행)");
        var store = new[] { (Sql, Rel) };
        V2Plan OnePlan(string root) => V2DatasetPlanner.Create(root, store, new[] { DataScale.S100 }, new[] { C2 }, new[] { Fixed }, 42);

        // (a) 같은 요청의 다른 실행이 먼저 발행 → 검증 후 Reused
        {
            string root = NewRoot("race");
            var plan = OnePlan(root);
            var gen = new CountingGenerator();
            bool raced = false;
            V2Artifact competitor = null;
            var r = V2DatasetRunner.Run(plan, false, CancellationToken.None, null, gen.Generate, (item, stage) =>
            {
                if (stage != V2BuildStage.Publish || raced) return;
                raced = true;
                competitor = V2DatasetBuilder.Build(gen.Last, item.Spec, item.Format, item.Shape, root);
            });
            var x = r.Items.Single();
            var scaleDir = Path.GetDirectoryName(plan.Items.Single().Directory);
            Check("경쟁 패자: 최종 폴더를 한 번 검증해 Reused", raced && x.Status == V2ItemStatus.Reused && x.Hash == C2Hash[Fixed], $"{x.Status} {x.Stage} {x.Message}");
            log.AppendLine($"      ↳ {x.Message}");
            Check("묶음 정확히 하나·승자 해시 유지·staging 없음",
                Directory.GetDirectories(scaleDir).Length == 1 && competitor != null && competitor.RestoredHash == C2Hash[Fixed] && NoStaging(root) &&
                !Throws(() => V2DatasetBuilder.VerifyPublished(plan.Items.Single().Directory, Sql, Rel), out _));
        }
        // (b) 경쟁자가 파일로 최종 경로를 점유 → Conflict, 파일 보존
        {
            string root = NewRoot("racef");
            var plan = OnePlan(root);
            string dir = plan.Items.Single().Directory;
            var r = V2DatasetRunner.Run(plan, false, CancellationToken.None, null, null, (item, stage) =>
            {
                if (stage == V2BuildStage.Publish && !File.Exists(dir)) File.WriteAllText(dir, "other");
            });
            var x = r.Items.Single();
            Check("경쟁자가 파일 점유 → Conflict, 점유 파일 보존, staging 없음",
                x.Status == V2ItemStatus.Conflict && File.Exists(dir) && File.ReadAllText(dir) == "other" && NoStaging(root) &&
                Directory.GetFileSystemEntries(Path.GetDirectoryName(dir)).Length == 1, $"{x.Status} {x.Message}");
            log.AppendLine($"      ↳ {Short(x.Message)}");
        }
        // (c) 경쟁자가 다른 상태(값 하나 변경)를 먼저 발행 → 재검증 실패 → Conflict, 경쟁자 묶음 보존
        {
            string root = NewRoot("racex");
            var plan = OnePlan(root);
            var item0 = plan.Items.Single();
            string alt = BuildAltered(item0);
            Dictionary<string, string> competitorSnap = null;
            var r = V2DatasetRunner.Run(plan, false, CancellationToken.None, null, null, (item, stage) =>
            {
                if (stage != V2BuildStage.Publish || Directory.Exists(item.Directory)) return;
                Directory.CreateDirectory(item.Directory);
                foreach (var f in Directory.GetFiles(alt)) File.Copy(f, Path.Combine(item.Directory, Path.GetFileName(f)));
                competitorSnap = Snapshot(item.Directory);
            });
            var x = r.Items.Single();
            Check("경쟁자의 다른 해시 묶음 → 재검증 실패 Conflict (Hash), 경쟁자 파일 SHA-256 보존, staging 없음",
                x.Status == V2ItemStatus.Conflict && x.Stage == V2BuildStage.Hash && competitorSnap != null && Same(competitorSnap, Snapshot(item0.Directory)) && NoStaging(root),
                $"{x.Status} {x.Stage} {x.Message}");
            log.AppendLine($"      ↳ {Short(x.Message)}");
        }
    }

    // ---------------- 7. 취소·진행·재시도 ----------------

    static void RunCancellation()
    {
        log.AppendLine("[Phase3.6] 7. 취소·진행·재시도");
        {
            string root = Path.Combine(tempRoot, "cancel-missing");
            var plan = C2Plan(root, Fixed);
            var gen = new CountingGenerator();
            V2RunProgress final = null;
            using var cts = new CancellationTokenSource();
            var r = V2DatasetRunner.Run(plan, true, cts.Token, p =>
            {
                final = p;
                if (p.Step == V2ItemStatus.Missing.ToString()) cts.Cancel();
            }, gen.Generate);
            Check("누락 경로 첫 항목 이후 취소: Missing 1개, 나머지 NotRun, 루트·Canonical 생성 없음",
                r.CancelRequested && r.Count(V2ItemStatus.Missing) == 1 && r.Count(V2ItemStatus.NotRun) == plan.Count - 1 &&
                SumOk(r, plan) && final.Completed == 1 && final.Step == "취소됨" && gen.Calls == 0 && !Directory.Exists(root), Statuses(r));
        }
        // 시작 전
        {
            string root = NewRoot("c0");
            var plan = C2Plan(root);
            var gen = new CountingGenerator();
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var r = V2DatasetRunner.Run(plan, false, cts.Token, null, gen.Generate);
                Check("시작 전 취소: 12개 NotRun, Canonical 0회, 파일 없음",
                    r.Count(V2ItemStatus.NotRun) == 12 && SumOk(r, plan) && gen.Calls == 0 && Snapshot(root).Count == 0 && r.CancelRequested, Statuses(r));
            }
        }
        // 그룹 공통 연산(Canonical 생성 직후)
        {
            string root = NewRoot("cg");
            var plan = C2Plan(root);
            using (var cts = new CancellationTokenSource())
            {
                var gen = new CountingGenerator { After = _ => cts.Cancel() };
                var r = V2DatasetRunner.Run(plan, false, cts.Token, null, gen.Generate);
                Check("Canonical 생성 직후 취소: 12개 NotRun (Cancelled 0), 파일 없음",
                    r.Count(V2ItemStatus.NotRun) == 12 && r.Count(V2ItemStatus.Cancelled) == 0 && SumOk(r, plan) && gen.Calls == 1 && Snapshot(root).Count == 0, Statuses(r));
            }
        }
        // 그룹 사이
        {
            string root = NewRoot("cb");
            var plan = C2Plan(root);
            var progress = new ProgressLog();
            using (var cts = new CancellationTokenSource())
            {
                var gen = new CountingGenerator();
                var r = V2DatasetRunner.Run(plan, false, cts.Token, p => { progress.On(p); if (p.Completed == 6) cts.Cancel(); }, gen.Generate);
                Check("그룹 사이 취소: FixedV1 6개 Created, WeightedV1 6개 NotRun, Canonical 1회",
                    r.Count(V2ItemStatus.Created) == 6 && r.Count(V2ItemStatus.NotRun) == 6 && SumOk(r, plan) && gen.Calls == 1 &&
                    r.Items.Where(i => i.Status == V2ItemStatus.Created).All(i => i.Item.Spec.Distribution == Fixed), Statuses(r));
                Check("그룹 사이 취소: 진행 단조·대상 이하·완료 6 유지", progress.Monotonic(12) && progress.Completed.Last() == 6);
            }
        }
        // 쓰기 배치 중 → 현재 항목 Cancelled, 이후 재시도
        {
            string root = NewRoot("cw");
            var plan = C2Plan(root);
            var target = plan.Items.ElementAt(2); // FixedV1 SQLite Sparse
            var progress = new ProgressLog();
            V2RunResult r;
            using (var cts = new CancellationTokenSource())
            {
                int writes = 0;
                r = V2DatasetRunner.Run(plan, false, cts.Token, progress.On, null, (item, stage) =>
                {
                    if (item == target && stage == V2BuildStage.Write && ++writes == 3) cts.Cancel();
                });
            }
            var cur = r.Items.Single(i => i.Item == target);
            Check("쓰기 배치 중 취소: 앞 2개 Created, 현재 Cancelled, 9개 NotRun",
                r.Count(V2ItemStatus.Created) == 2 && cur.Status == V2ItemStatus.Cancelled && r.Count(V2ItemStatus.NotRun) == 9 && SumOk(r, plan) && r.Count(V2ItemStatus.Failed) == 0, Statuses(r));
            Check("쓰기 취소: 현재 항목 최종 경로·staging 없음, 진행 완료 2", !Directory.Exists(target.Directory) && NoStaging(root) && progress.Monotonic(12) && progress.Completed.Last() == 2);
            var snap = Snapshot(root);
            var gen = new CountingGenerator();
            var retry = V2DatasetRunner.Run(plan, false, CancellationToken.None, null, gen.Generate);
            Check("재실행: 완료된 2개 Reused, 나머지 10개 Created, 해시 일치",
                retry.Count(V2ItemStatus.Reused) == 2 && retry.Count(V2ItemStatus.Created) == 10 && SumOk(retry, plan) &&
                retry.Items.All(i => i.Hash == C2Hash[i.Item.Spec.Distribution]), Statuses(retry));
            Check("재실행 후 먼저 발행한 2개 SHA-256 보존, staging 없음", Contains(snap, Snapshot(root)) && NoStaging(root));
        }
        foreach (var boundary in new[] { V2BuildStage.ReadBack, V2BuildStage.Manifest })
        {
            string root = NewRoot("cf");
            var plan = C2Plan(root, Fixed);
            var target = plan.Items.First();
            var stages = new List<V2BuildStage>();
            using var cts = new CancellationTokenSource();
            var r = V2DatasetRunner.Run(plan, false, cts.Token, null, null, (item, stage) =>
            {
                stages.Add(stage);
                if (item == target && stage == boundary) cts.Cancel();
            });
            Check($"{boundary} 경계 취소: 후속 단계 미진입, 현재 Cancelled, 최종 파일·staging 없음",
                stages.LastOrDefault() == boundary && r.CancelRequested && r.Items.First().Status == V2ItemStatus.Cancelled &&
                r.Count(V2ItemStatus.NotRun) == plan.Count - 1 && r.Completed == 0 && SumOk(r, plan) &&
                !Directory.Exists(target.Directory) && NoStaging(root), $"{Statuses(r)} / {string.Join(", ", stages)}");
        }
        // 발행 직전
        {
            string root = NewRoot("cp");
            var plan = C2Plan(root);
            var target = plan.Items.ElementAt(4); // FixedV1 LiteDB Document
            V2RunResult r;
            using (var cts = new CancellationTokenSource())
                r = V2DatasetRunner.Run(plan, false, cts.Token, null, null, (item, stage) => { if (item == target && stage == V2BuildStage.Publish) cts.Cancel(); });
            Check("발행 직전 취소: 앞 4개 Created, 현재 Cancelled, 7개 NotRun, 현재 경로·staging 없음",
                r.Count(V2ItemStatus.Created) == 4 && r.Items.Single(i => i.Item == target).Status == V2ItemStatus.Cancelled && r.Count(V2ItemStatus.NotRun) == 7 &&
                SumOk(r, plan) && !Directory.Exists(target.Directory) && NoStaging(root), Statuses(r));
        }
        // 기존 재개방 경계 (생성 모드와 검증 모드)
        {
            string root = NewRoot("cr");
            var plan = C2Plan(root);
            V2DatasetRunner.Run(plan, false, CancellationToken.None);
            var snap = Snapshot(root);
            foreach (bool verifyOnly in new[] { false, true })
            {
                var progress = new ProgressLog();
                V2RunResult r;
                using (var cts = new CancellationTokenSource())
                    r = V2DatasetRunner.Run(plan, verifyOnly, cts.Token, p => { progress.On(p); if (p.Completed == 3) cts.Cancel(); });
                var ok = verifyOnly ? V2ItemStatus.Verified : V2ItemStatus.Reused;
                Check($"{(verifyOnly ? "Verify Existing" : "생성")} 기존 재개방 직후 취소: 3개 {ok}, 9개 NotRun, 파일 불변",
                    r.Count(ok) == 3 && r.Count(V2ItemStatus.NotRun) == 9 && SumOk(r, plan) && progress.Monotonic(12) && Same(snap, Snapshot(root)), Statuses(r));

                var first = plan.Items.First();
                using var beforeRead = new CancellationTokenSource();
                r = V2DatasetRunner.Run(plan, verifyOnly, beforeRead.Token, p =>
                {
                    if (p.Current == first.Label && p.Step == V2DatasetRunner.ExistingReadBackStep) beforeRead.Cancel();
                });
                Check($"{(verifyOnly ? "Verify Existing" : "생성")} 기존 재개방 단계 취소: 현재 Cancelled, 나머지 NotRun, 파일 불변",
                    r.CancelRequested && r.Items.First().Status == V2ItemStatus.Cancelled && r.Completed == 0 &&
                    r.Count(V2ItemStatus.NotRun) == plan.Count - 1 && SumOk(r, plan) && Same(snap, Snapshot(root)), Statuses(r));
            }
        }
    }

    // ---------------- 8. 공통 Canonical 생성 실패 ----------------

    static void RunGroupFailure()
    {
        log.AppendLine("[Phase3.6] 8. 공통 Canonical 생성 실패");
        string root = NewRoot("gf");
        var plan = C2Plan(root);
        CanonicalGenerationResult Gen(CanonicalDataSpec s) =>
            s.Distribution == Weighted ? throw new InvalidOperationException("주입된 생성 실패") : CanonicalDataGenerator.Generate(s);
        var r = V2DatasetRunner.Run(plan, false, CancellationToken.None, null, Gen);
        Check("WeightedV1 생성 실패: 6개 Failed(공통 원인), FixedV1 6개 Created",
            r.Count(V2ItemStatus.Failed) == 6 && r.Count(V2ItemStatus.Created) == 6 && SumOk(r, plan) &&
            r.Items.Where(i => i.Status == V2ItemStatus.Failed).All(i => i.Item.Spec.Distribution == Weighted && i.Message.Contains("주입된 생성 실패")), Statuses(r));
        var rv = V2DatasetRunner.Run(plan, true, CancellationToken.None, null, Gen);
        Check("검증 전용에서 생성 실패 그룹의 누락 항목은 Missing, 정상 6개 Verified",
            rv.Count(V2ItemStatus.Missing) == 6 && rv.Count(V2ItemStatus.Verified) == 6 && SumOk(rv, plan), Statuses(rv));
    }
}
