using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

/// <summary>V2 생성 계획의 한 항목: 저장 쌍 × 논리 요청과 예상 DatasetId·최종 경로.</summary>
internal sealed class V2PlanItem
{
    public V2StorageFormat Format;
    public DataShape Shape;
    public CanonicalDataSpec Spec;
    public string DatasetId;
    public string Directory;

    public string Label => $"{Spec.RuntimeScale} / {Spec.Complexity} / {Spec.Distribution} / Seed {Spec.DataSeed} / {Format} × {Shape}";
}

/// <summary>같은 논리 요청(Scale·Complexity·Distribution·Seed·MasterProfile)을 공유하는 저장 쌍 묶음. Canonical은 묶음당 한 번만 만든다.</summary>
internal sealed class V2PlanGroup
{
    public CanonicalDataSpec Spec;
    public string DatasetId;
    public List<V2PlanItem> Items = new List<V2PlanItem>();
}

internal sealed class V2Plan
{
    public string OutputRoot;
    public int Seed;
    public List<V2PlanGroup> Groups = new List<V2PlanGroup>();
    public IEnumerable<V2PlanItem> Items => Groups.SelectMany(g => g.Items);
    public int Count => Groups.Sum(g => g.Items.Count);
}

internal enum V2ItemStatus { Created, Reused, Verified, Missing, Conflict, Failed, Cancelled, NotRun }

/// <summary>항목 결과. 복원 Canonical은 보관하지 않고 작은 메타데이터만 남긴다.</summary>
internal sealed class V2ItemResult
{
    public V2PlanItem Item;
    public V2ItemStatus Status;
    public V2BuildStage? Stage;
    public string Hash;
    public long PhysicalTotal;
    public long Size;
    public string Message;
    public Exception Cause;
}

internal sealed class V2RunResult
{
    public bool VerifyOnly;
    public int Total;
    public List<V2ItemResult> Items = new List<V2ItemResult>();
    public bool CancelRequested;
    public int Count(V2ItemStatus s) => Items.Count(i => i.Status == s);
    /// <summary>진행 완료 수: Created·Reused·Verified·Missing·Conflict·Failed.</summary>
    public int Completed => Items.Count(i => i.Status != V2ItemStatus.Cancelled && i.Status != V2ItemStatus.NotRun);

    public string Summary =>
        $"대상 {Total}개 — 생성 {Count(V2ItemStatus.Created)}, 재사용 {Count(V2ItemStatus.Reused)}, 검증 {Count(V2ItemStatus.Verified)}, " +
        $"누락 {Count(V2ItemStatus.Missing)}, 충돌 {Count(V2ItemStatus.Conflict)}, 실패 {Count(V2ItemStatus.Failed)}, " +
        $"취소 {Count(V2ItemStatus.Cancelled)}, 미시작 {Count(V2ItemStatus.NotRun)}";
}

/// <summary>진행 스냅샷. 작업자 스레드가 만들고 Editor 메인 스레드가 읽는다.</summary>
internal sealed class V2RunProgress
{
    public int Completed;
    public int Total;
    public string Current;
    public string Step;
}

/// <summary>
/// V2 데이터셋 계획기. 선택 축에서 중복 없는 (Format, Shape, Scale, Complexity, Distribution, Seed) 항목을 결정론적 순서로 만든다.
/// 파일 I/O를 하지 않는다. 순서: Scale 오름차순 → C1~C3 → FixedV1→WeightedV1 → SQLite→LiteDB → Relational→Document→Sparse.
/// </summary>
internal static class V2DatasetPlanner
{
    public static readonly DataScale[] AllScales = { DataScale.S100, DataScale.S1K, DataScale.S10K, DataScale.S100K };
    public static readonly DataComplexity[] AllComplexities = { DataComplexity.C1_Low, DataComplexity.C2_Mid, DataComplexity.C3_High };
    public static readonly DistributionProfile[] AllDistributions = { DistributionProfile.FixedV1, DistributionProfile.WeightedV1 };

    public static V2Plan Create(string outputRoot, IEnumerable<(V2StorageFormat Format, DataShape Shape)> stores, IEnumerable<DataScale> scales,
        IEnumerable<DataComplexity> complexities, IEnumerable<DistributionProfile> distributions, int seed)
    {
        if (string.IsNullOrWhiteSpace(outputRoot)) throw new ArgumentException("출력 루트가 비어 있음", nameof(outputRoot));
        var storeList = stores.Distinct().Where(s => V2DatasetBuilder.IsSupported(s.Format, s.Shape))
            .OrderBy(s => (int)s.Format).ThenBy(s => (int)s.Shape).ToList();
        var plan = new V2Plan { OutputRoot = outputRoot, Seed = seed };
        foreach (var scale in scales.Distinct().OrderBy(s => (int)s))
        foreach (var complexity in complexities.Distinct().OrderBy(c => (int)c))
        foreach (var distribution in distributions.Distinct().OrderBy(d => (int)d))
        {
            var spec = new CanonicalDataSpec
            {
                RuntimeScale = scale, Complexity = complexity, Distribution = distribution, DataSeed = seed,
                MasterProfile = MasterProfile.RuntimeDefaultV1,
            };
            spec.Validate();
            var group = new V2PlanGroup { Spec = spec, DatasetId = CanonicalDataGenerator.ComputeDatasetId(spec) };
            foreach (var (format, shape) in storeList)
                group.Items.Add(new V2PlanItem
                {
                    Format = format, Shape = shape, Spec = spec, DatasetId = group.DatasetId,
                    Directory = V2DatasetPath.ArtifactDirectory(outputRoot, format, shape, scale.ToString(), group.DatasetId),
                });
            if (group.Items.Count > 0) plan.Groups.Add(group);
        }
        return plan;
    }

    /// <summary>현재 시드의 전 축 계획 (2 Format × 3 Shape × 4 Scale × 3 Complexity × 2 Distribution = 144).</summary>
    public static V2Plan All(string outputRoot, int seed) =>
        Create(outputRoot, V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All), AllScales, AllComplexities, AllDistributions, seed);
}

/// <summary>
/// 계획을 순차 실행한다. Editor 창과 배치가 같은 실행기를 쓴다. Unity API를 호출하지 않으므로 작업자 스레드에서 실행할 수 있다.
/// 생성 실행: 없음 → Build(Created), 정상 기존 묶음 → VerifyPublished + 요청·해시 대조(Reused), 점유·검증 실패 → Conflict.
/// 검증 전용: 정상 → Verified, 없음 → Missing, 파일 점유 → Conflict, 검증 실패 → Failed. 디렉터리·파일을 만들거나 바꾸지 않는다.
/// </summary>
internal static class V2DatasetRunner
{
    internal const string ExistingReadBackStep = "기존 파일 재개방";

    /// <param name="generate">테스트용 Canonical 생성기 대체 (호출 횟수 관찰). 기본은 CanonicalDataGenerator.Generate.</param>
    /// <param name="onStage">항목별 빌드 및 기존 파일 재개방 단계 관찰. 건수는 늘리지 않는다.</param>
    public static V2RunResult Run(V2Plan plan, bool verifyOnly, CancellationToken ct, Action<V2RunProgress> progress = null,
        Func<CanonicalDataSpec, CanonicalGenerationResult> generate = null, Action<V2PlanItem, V2BuildStage> onStage = null)
    {
        if (plan == null) throw new ArgumentNullException(nameof(plan));
        generate = generate ?? CanonicalDataGenerator.Generate;
        var run = new V2RunResult { VerifyOnly = verifyOnly, Total = plan.Count };
        var done = new HashSet<V2PlanItem>();

        void Report(string current, string step) =>
            progress?.Invoke(new V2RunProgress { Completed = run.Completed, Total = run.Total, Current = current, Step = step });
        void Record(V2ItemResult r)
        {
            run.Items.Add(r);
            done.Add(r.Item);
            Report(r.Item.Label, r.Status.ToString());
        }
        void MarkCancelled(V2PlanItem current = null)
        {
            if (current != null) Record(new V2ItemResult { Item = current, Status = V2ItemStatus.Cancelled, Message = "항목 진행 중 취소" });
            foreach (var item in plan.Items)
                if (!done.Contains(item)) { run.Items.Add(new V2ItemResult { Item = item, Status = V2ItemStatus.NotRun }); done.Add(item); }
            run.CancelRequested = true;
            Report(null, "취소됨");
        }

        bool StopIfRequested()
        {
            if (!ct.IsCancellationRequested) return false;
            MarkCancelled();
            return true;
        }

        Report(null, "시작");
        foreach (var group in plan.Groups)
        {
            string groupLabel = $"{group.Spec.RuntimeScale} / {group.Spec.Complexity} / {group.Spec.Distribution} / Seed {group.Spec.DataSeed}";
            if (StopIfRequested()) return run;

            // 검증 전용에서 그룹 전체가 비어 있으면 Canonical을 만들지 않는다.
            if (verifyOnly && group.Items.All(i => !System.IO.Directory.Exists(i.Directory) && !File.Exists(i.Directory)))
            {
                foreach (var item in group.Items)
                {
                    if (StopIfRequested()) return run;
                    Record(new V2ItemResult { Item = item, Status = V2ItemStatus.Missing, Message = "경로 없음" });
                }
                continue;
            }

            Report(groupLabel, "Canonical 생성");
            CanonicalGenerationResult canonical;
            try
            {
                ct.ThrowIfCancellationRequested();
                canonical = generate(group.Spec);
                if (canonical?.Manifest == null || canonical.Manifest.DatasetId != group.DatasetId)
                    throw new InvalidOperationException($"Canonical DatasetId가 계획과 다름: {canonical?.Manifest?.DatasetId} ≠ {group.DatasetId}");
            }
            catch (OperationCanceledException)
            {
                MarkCancelled();
                return run;
            }
            catch (Exception ex)
            {
                // 공통 원인은 작업이 필요한 항목에만 실패로 남긴다. 검증 전용의 누락 항목은 Missing.
                foreach (var item in group.Items)
                {
                    if (StopIfRequested()) return run;
                    bool absent = !System.IO.Directory.Exists(item.Directory) && !File.Exists(item.Directory);
                    Record(new V2ItemResult
                    {
                        Item = item, Status = verifyOnly && absent ? V2ItemStatus.Missing : V2ItemStatus.Failed,
                        Message = verifyOnly && absent ? "경로 없음" : "Canonical 생성 실패: " + ex.Message,
                        Cause = ex,
                    });
                }
                continue;
            }
            foreach (var item in group.Items)
            {
                if (StopIfRequested()) return run;
                try
                {
                    Record(Process(item, canonical, plan.OutputRoot, verifyOnly, ct, (stage, step) =>
                    {
                        Report(item.Label, step);
                        onStage?.Invoke(item, stage);
                    }));
                }
                catch (OperationCanceledException) { MarkCancelled(item); return run; }
            }
            canonical = null; // 한 그룹의 Canonical만 메모리에 둔다.
        }
        if (!StopIfRequested()) Report(null, "완료");
        return run;
    }

    static V2ItemResult Process(V2PlanItem item, CanonicalGenerationResult canonical, string outputRoot, bool verifyOnly,
        CancellationToken ct, Action<V2BuildStage, string> onStage)
    {
        string dir = item.Directory;
        if (File.Exists(dir))
            return new V2ItemResult { Item = item, Status = V2ItemStatus.Conflict, Stage = V2BuildStage.Conflict, Message = $"파일이 최종 경로를 점유: {dir}" };
        if (System.IO.Directory.Exists(dir))
            return VerifyExisting(item, canonical, verifyOnly ? V2ItemStatus.Verified : V2ItemStatus.Reused,
                verifyOnly ? V2ItemStatus.Failed : V2ItemStatus.Conflict, ct, onStage);
        if (verifyOnly)
            return new V2ItemResult { Item = item, Status = V2ItemStatus.Missing, Message = "경로 없음" };

        try
        {
            var a = V2DatasetBuilder.Build(canonical, item.Spec, item.Format, item.Shape, outputRoot, ct,
                stage => onStage(stage, stage.ToString()));
            if (a.RestoredHash != canonical.Manifest.CanonicalStateHash)
                return Fail(item, V2ItemStatus.Failed, V2BuildStage.Hash, "발행 직후 재개방 해시가 요청과 다름");
            return Success(item, V2ItemStatus.Created, a);
        }
        catch (V2ArtifactException ex) when (ex.Stage == V2BuildStage.Cancelled)
        {
            throw new OperationCanceledException(ex.Message, ex, ct);
        }
        catch (V2ArtifactException ex) when (ex.Stage == V2BuildStage.Conflict)
        {
            // 다른 실행이 같은 목적지를 먼저 발행했다. 새로 보이는 최종 폴더를 같은 요청으로 한 번만 읽기 전용 검증한다.
            if (System.IO.Directory.Exists(dir) && !File.Exists(dir))
            {
                var again = VerifyExisting(item, canonical, V2ItemStatus.Reused, V2ItemStatus.Conflict, ct, onStage);
                if (again.Status == V2ItemStatus.Reused) again.Message = "경쟁 발행 후 검증하여 재사용";
                else again.Message = "경쟁 발행 검증 실패: " + again.Message;
                return again;
            }
            return Fail(item, V2ItemStatus.Conflict, V2BuildStage.Conflict, "충돌 후 최종 경로가 점유되었거나 사라짐: " + ex.Message);
        }
        catch (V2ArtifactException ex)
        {
            return Fail(item, V2ItemStatus.Failed, ex.Stage, ex.Message, ex);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            return Fail(item, V2ItemStatus.Failed, null, ex.GetType().Name + ": " + ex.Message, ex);
        }
    }

    /// <summary>실제 DB·Manifest를 읽기 전용 재개방하고 요청 필드·버전·복원 해시를 새 Canonical과 대조한다. Manifest나 DatasetId만으로 승인하지 않는다.</summary>
    static V2ItemResult VerifyExisting(V2PlanItem item, CanonicalGenerationResult canonical, V2ItemStatus ok,
        V2ItemStatus bad, CancellationToken ct, Action<V2BuildStage, string> onStage)
    {
        onStage(V2BuildStage.ReadBack, ExistingReadBackStep);
        ct.ThrowIfCancellationRequested();
        V2Artifact a;
        try { a = V2DatasetBuilder.VerifyPublished(item.Directory, item.Format, item.Shape); }
        catch (V2ArtifactException ex) { ct.ThrowIfCancellationRequested(); return Fail(item, bad, ex.Stage, ex.Message, ex); }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            ct.ThrowIfCancellationRequested();
            return Fail(item, bad, null, ex.GetType().Name + ": " + ex.Message, ex);
        }
        ct.ThrowIfCancellationRequested();

        var m = a.Manifest;
        var want = canonical.Manifest;
        if (m.DatasetId != item.DatasetId || m.DatasetId != want.DatasetId ||
            (m.DataSeed, m.RuntimeScale, m.RuntimeEntityCount, m.Complexity, m.MasterScale, m.DistributionProfile) !=
            (want.DataSeed, want.RuntimeScale, want.RuntimeEntityCount, want.Complexity, want.MasterScale, want.DistributionProfile))
            return Fail(item, bad, V2BuildStage.Manifest, "기존 묶음의 생성 요청이 선택 요청과 다름");
        if (m.StorageSchemaVersion != V2DatasetBuilder.StorageSchemaVersion || m.SchemaVersion != want.SchemaVersion ||
            m.GeneratorVersion != want.GeneratorVersion || m.CanonicalHashFormatVersion != want.CanonicalHashFormatVersion)
            return Fail(item, bad, V2BuildStage.Manifest, "기존 묶음의 버전이 현재 버전과 다름");
        if (a.RestoredHash != want.CanonicalStateHash)
            return Fail(item, bad, V2BuildStage.Hash, $"기존 묶음의 재개방 해시 {a.RestoredHash}가 요청 Canonical 해시 {want.CanonicalStateHash}와 다름");
        return Success(item, ok, a);
    }

    static V2ItemResult Success(V2PlanItem item, V2ItemStatus status, V2Artifact a) => new V2ItemResult
    {
        Item = item, Status = status, Hash = a.RestoredHash,
        PhysicalTotal = a.Manifest.PhysicalRecordCounts?.Values.Sum() ?? 0, Size = a.Manifest.DataSourceSize ?? 0,
    };

    static V2ItemResult Fail(V2PlanItem item, V2ItemStatus status, V2BuildStage? stage, string message, Exception cause = null) =>
        new V2ItemResult { Item = item, Status = status, Stage = stage, Message = message, Cause = cause };
}
