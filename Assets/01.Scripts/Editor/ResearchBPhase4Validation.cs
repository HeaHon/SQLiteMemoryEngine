using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LiteDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 4 연구 B Hot-Path 검증·빠른 측정 배치.
/// 기존에 발행·재개방 검증된 Seed 42 / RuntimeDefaultV1 / FixedV1 여섯 저장 조합을 VerifyPublished로 확인하고 읽기 전용으로 적재한다.
/// 두 C# 기준군과 SQLite Native·ORM(SQLite 세 Shape), LiteDB(LiteDB 세 Shape)가 WorkloadSeed 100의 같은 명령을 재생하며,
/// 결과는 기준 C#(Collection)과 반환 필드·순서까지, 최종 상태는 Canonical 해시로 대조한다.
/// 실행: Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchBPhase4Validation.RunPhase4
///   -sme4InputRoot &lt;V2 발행 루트(읽기 전용)&gt; -sme4ReportRoot &lt;보고 경로&gt;
///   [-sme4Scales S100] [-sme4Complexities C1_Low,C2_Mid,C3_High] [-sme4Ops H01,...] [-sme4Warmup 16] [-sme4Measure 128] [-sme4Batch 16] [-sme4Source "&lt;커밋·작업 트리&gt;"]
/// </summary>
public static class ResearchBPhase4Validation
{
    const int Seed = 42;
    const double FrameBudgetMs = 1000.0 / 60.0;

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string runId, runDir, logPath;
    static bool allocCounterAvailable;
    static ProfilerRecorder gcRecorder; // "GC Allocated In Frame": 배치 실행 중 한 프레임 안에서 누적되는 관리 할당 바이트
    static bool recorderAvailable;
    static long recorderNoisePer1000;
    static long Allocated() => allocCounterAvailable ? GC.GetAllocatedBytesForCurrentThread() : recorderAvailable ? gcRecorder.CurrentValue : 0;
    static bool ExactAlloc => allocCounterAvailable || recorderAvailable;

    static readonly (V2StorageFormat Format, DataShape Shape)[] Stores =
    {
        (V2StorageFormat.SQLite, DataShape.Relational), (V2StorageFormat.SQLite, DataShape.Document), (V2StorageFormat.SQLite, DataShape.Sparse),
        (V2StorageFormat.LiteDB, DataShape.Relational), (V2StorageFormat.LiteDB, DataShape.Document), (V2StorageFormat.LiteDB, DataShape.Sparse),
    };

    // ---------------- 진입점 ----------------

    public static void RunPhase4()
    {
        int exitCode;
        passed = failed = 0;
        log.Clear();
        logPath = null;
        runId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        try
        {
            var args = Args();
            string inputRoot = Full(Arg(args, "InputRoot", null) ?? throw new ArgumentException("-sme4InputRoot 필요"));
            string reportRoot = Full(Arg(args, "ReportRoot", null) ?? throw new ArgumentException("-sme4ReportRoot 필요"));
            var scales = Parse<DataScale>(Arg(args, "Scales", "S100"));
            var complexities = Parse<DataComplexity>(Arg(args, "Complexities", "C1_Low,C2_Mid,C3_High"));
            var ops = Parse<HotOp>(Arg(args, "Ops", string.Join(",", HotOps.All)));
            int warmup = PositiveInt(Arg(args, "Warmup", "16"), "Warmup", allowZero: true);
            int measure = PositiveInt(Arg(args, "Measure", "128"), "Measure");
            int batch = PositiveInt(Arg(args, "Batch", "16"), "Batch");
            string source = Arg(args, "Source", "-");
            bool edgeFixture = !string.Equals(Arg(args, "EdgeFixture", "true"), "false", StringComparison.OrdinalIgnoreCase);

            if (!Directory.Exists(V2DatasetPath.V2Root(inputRoot))) throw new DirectoryNotFoundException("입력 V2 루트 없음: " + V2DatasetPath.V2Root(inputRoot));
            foreach (var forbidden in new[] { inputRoot, Full(Application.streamingAssetsPath), Full(Application.dataPath) })
                if (Overlaps(forbidden, reportRoot)) throw new ArgumentException($"보고 경로가 보호 경로와 겹침: {reportRoot} ↔ {forbidden}");

            runDir = Path.Combine(reportRoot, runId);
            Directory.CreateDirectory(runDir);
            logPath = Path.Combine(runDir, "phase4.log");
            string scratch = Path.Combine(runDir, "scratch");

            Log($"[Phase4] run {runId}, PID {Process.GetCurrentProcess().Id}, 소스 {source}");
            Log($"[Phase4] 입력 {inputRoot} (읽기 전용), 보고 {runDir}");
            Log($"[Phase4] Seed {Seed}, RuntimeDefaultV1, FixedV1, WorkloadSeed {HotWorkload.WorkloadSeed}, Scale [{string.Join(",", scales)}], Complexity [{string.Join(",", complexities)}], Ops [{string.Join(",", ops)}]");
            Log($"[Phase4] 프로파일: 워밍업 {warmup}, 측정 {measure}, 배치 {batch} Entity, 인덱스 {HotPathSession.IndexProfile}");

            var environment = CaptureEnvironment(args, inputRoot, warmup, measure, batch, source);
            var datasets = new JArray();
            foreach (var scale in scales)
                foreach (var complexity in complexities)
                    RunDataset(datasets, inputRoot, scratch, scale, complexity, ops, warmup, measure, batch, edgeFixture && scale == DataScale.S100 && complexity != DataComplexity.C1_Low);

            var report = new JObject
            {
                ["RunId"] = runId,
                ["Environment"] = environment,
                ["Datasets"] = datasets,
                ["Passed"] = passed,
                ["Failed"] = failed,
                ["Note"] = "측정값은 Unity Editor 배치(Mono)의 빠른 프로파일이다. 프레임 예산 점유율은 P99/16.67ms로 계산한 참고값이며 목표나 합격 기준이 아니다.",
            };
            File.WriteAllText(Path.Combine(runDir, "phase4-report.json"), report.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(runDir, "phase4-report.md"), Markdown(report), new UTF8Encoding(false));
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            Log($"[Phase4] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Log("[Phase4] 예상 밖 예외: " + ex);
            Debug.LogError(log.ToString());
            exitCode = 2;
        }
        if (gcRecorder.Valid) gcRecorder.Dispose();
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 데이터셋 ----------------

    sealed class EngineSpec
    {
        public string Engine, Shape;
        public Func<HotPathSession> Create;
    }

    static void RunDataset(JArray datasets, string inputRoot, string scratch, DataScale scale, DataComplexity complexity, List<HotOp> ops, int warmup, int measure, int batch, bool edgeFixture)
    {
        var spec = new CanonicalDataSpec { RuntimeScale = scale, Complexity = complexity, MasterProfile = MasterProfile.RuntimeDefaultV1, DataSeed = Seed, Distribution = DistributionProfile.FixedV1 };
        string datasetId = CanonicalDataGenerator.ComputeDatasetId(spec);
        string label = $"{scale}/{complexity}/FixedV1";
        Log($"[Phase4] ===== {label} ({datasetId})");
        var result = new JObject { ["Kind"] = "Published", ["Scale"] = scale.ToString(), ["Complexity"] = complexity.ToString(), ["Distribution"] = "FixedV1", ["DatasetId"] = datasetId };

        // 1. 여섯 발행물을 시작 전 검증하고 원본 SHA-256을 기록한다.
        var artifacts = new Dictionary<(V2StorageFormat, DataShape), V2Artifact>();
        var sources = new JArray();
        var shaBefore = new Dictionary<string, string>();
        foreach (var (format, shape) in Stores)
        {
            string dir = V2DatasetPath.ArtifactDirectory(inputRoot, format, shape, scale.ToString(), datasetId);
            var sw = Stopwatch.StartNew();
            var artifact = V2DatasetBuilder.VerifyPublished(dir, format, shape);
            sw.Stop();
            artifacts[(format, shape)] = artifact;
            foreach (var f in new[] { artifact.DbPath, artifact.ManifestPath }) shaBefore[f] = Sha256(f);
            bool hashOk = artifact.RestoredHash == artifact.Manifest.CanonicalStateHash;
            Check(hashOk, $"{label} {format}/{shape}: VerifyPublished 통과, 복원 해시 = Manifest 해시");
            sources.Add(new JObject
            {
                ["Format"] = format.ToString(), ["Shape"] = shape.ToString(), ["DbPath"] = artifact.DbPath,
                ["DataSourceSize"] = artifact.Manifest.DataSourceSize, ["DbSha256"] = shaBefore[artifact.DbPath],
                ["ManifestSha256"] = shaBefore[artifact.ManifestPath], ["VerifyMs"] = sw.Elapsed.TotalMilliseconds, ["RestoredHash"] = artifact.RestoredHash,
            });
        }
        var reference = artifacts[(V2StorageFormat.SQLite, DataShape.Relational)];
        string initialHash = reference.RestoredHash;
        Check(artifacts.Values.All(a => a.RestoredHash == initialHash), $"{label}: 여섯 저장 조합의 복원 해시 일치 ({initialHash.Substring(0, 12)}…)");
        Check(reference.Restored.Complexity == complexity && reference.Restored.Runtime.Entities.Count == spec.RuntimeEntityCount, $"{label}: 복원 Complexity·Entity 수가 요청과 일치");
        result["InitialCanonicalHash"] = initialHash;
        result["Sources"] = sources;

        // 기준군은 VerifyPublished가 실제 파일에서 복원한 Canonical의 독립 복제본으로 초기화한다 (Master는 읽기 전용 공유).
        var canonical = reference.Restored;
        var paths = artifacts.ToDictionary(kv => kv.Key, kv => kv.Value.DbPath);
        RunEngines(result, label, scratch, canonical, initialHash, paths, ops, warmup, measure, batch);

        // 원본 무결성: 실행 후 SHA-256이 그대로인지 확인한다.
        var changed = shaBefore.Where(kv => Sha256(kv.Key) != kv.Value).Select(kv => kv.Key).ToList();
        Check(changed.Count == 0, $"{label}: 원본 DB·Manifest {shaBefore.Count}개 SHA-256 전후 일치" + (changed.Count > 0 ? " — 변경: " + string.Join(", ", changed) : ""));
        result["SourcesPreserved"] = changed.Count == 0;
        datasets.Add(result);

        if (edgeFixture) datasets.Add(RunEdgeFixture(label, datasetId, scratch, canonical, ops, warmup, measure, batch));
    }

    static List<EngineSpec> Engines(CanonicalDataSet canonical, Dictionary<(V2StorageFormat, DataShape), string> paths)
    {
        string Db(V2StorageFormat f, DataShape s) => paths[(f, s)];
        var engines = new List<EngineSpec>
        {
            new EngineSpec { Engine = "Collection", Shape = "Canonical", Create = () => new CollectionSession(canonical) },
            new EngineSpec { Engine = "OptimizedCollection", Shape = "Canonical", Create = () => new OptimizedCollectionSession(canonical) },
        };
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
        {
            var s = shape;
            engines.Add(new EngineSpec { Engine = "SQLiteNative", Shape = s.ToString(), Create = () => new SqliteNativeSession(Db(V2StorageFormat.SQLite, s), s) });
        }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
        {
            var s = shape;
            engines.Add(new EngineSpec { Engine = "SQLiteORM", Shape = s.ToString(), Create = () => new SqliteOrmSession(Db(V2StorageFormat.SQLite, s), s) });
        }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
        {
            var s = shape;
            engines.Add(new EngineSpec
            {
                Engine = "LiteDB", Shape = s.ToString(),
                Create = () => s == DataShape.Document ? (HotPathSession)new LiteDbDocumentSession(Db(V2StorageFormat.LiteDB, s)) : new LiteDbFlatSession(Db(V2StorageFormat.LiteDB, s), s),
            });
        }

        return engines;
    }

    static void RunEngines(JObject result, string label, string scratch, CanonicalDataSet canonical, string initialHash,
        Dictionary<(V2StorageFormat, DataShape), string> paths, List<HotOp> ops, int warmup, int measure, int batch)
    {
        var complexity = canonical.Complexity;
        var engines = Engines(canonical, paths);

        // 각 세션의 초기 적재 상태가 원본 Canonical과 같은지 내보내기 경로로 확인한다 (측정 밖).
        var initial = new JArray();
        foreach (var e in engines)
        {
            try
            {
                using (var session = e.Create())
                {
                    var sw = Stopwatch.StartNew();
                    var state = session.ExportState(scratch);
                    sw.Stop();
                    string hash = CanonicalStateHash.Compute(state);
                    int issues = CanonicalStateValidator.Validate(state).Count;
                    Check(hash == initialHash && issues == 0, $"{label} {e.Engine}/{e.Shape}: 초기 적재 상태 해시 일치·검증기 이슈 0 (적재 {session.HydrationMs:F2}ms, 준비 {session.PrepareMs:F2}ms)");
                    var row = new JObject { ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["HydrationMs"] = session.HydrationMs, ["PrepareMs"] = session.PrepareMs, ["ExportMs"] = sw.Elapsed.TotalMilliseconds, ["Hash"] = hash, ["ValidatorIssues"] = issues };
                    if (session is SqliteSessionBase || session is LiteDbSessionBase)
                        row["RangeIndexRegression"] = CheckRangeIndexes(label, session);
                    if (complexity == DataComplexity.C3_High)
                        row["CooldownRegression"] = CheckCooldown(label, session, canonical);
                    initial.Add(row);
                }
            }
            catch (Exception ex)
            {
                Check(false, $"{label} {e.Engine}/{e.Shape}: 초기 적재 실패 — {ex.GetType().Name}: {ex.Message}");
                initial.Add(new JObject { ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Error"] = ex.ToString() });
            }
        }
        result["InitialLoad"] = initial;

        // 3. 연산별 재생·대조·측정.
        var opResults = new JArray();
        foreach (var op in ops)
        {
            if (!HotOps.IsSupported(op, complexity))
            {
                Log($"[Phase4] {label} {op}: {complexity}에서 Unsupported (최소 {HotOps.MinComplexity(op)})");
                foreach (var e in engines)
                    opResults.Add(new JObject { ["Op"] = op.ToString(), ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = "Unsupported" });
                continue;
            }
            foreach (var row in RunOp(label, scratch, canonical, op, engines, warmup, measure, batch)) opResults.Add(row);
        }
        result["Operations"] = opResults;
    }

    // 초기 적재 세션에서만 실행한다. 회귀 검사 이후 이 세션은 해제되므로 측정 상태에 영향이 없다.
    static JObject CheckRangeIndexes(string label, HotPathSession session)
    {
        bool document = session.Shape == DataShape.Document.ToString();
        List<string> actual;
        string expected;
        if (session is SqliteSessionBase sqlite)
        {
            actual = sqlite.InspectRangeIndexes();
            expected = document
                ? "CREATE INDEX p4_ix_zone ON v2_entities (json_extract(payload, '$.transform.zone_id'))"
                : "CREATE INDEX p4_ix_zone ON v2_transform_state (zone_id)";
        }
        else
        {
            actual = ((LiteDbSessionBase)session).InspectRangeIndexes();
            expected = document ? "p4_ix_zone:$.transform.zone_id:False" : "p4_ix_zone:$.zone_id:False";
        }
        bool ok = actual.Count == 1 && actual[0] == expected;
        Check(ok, $"{label} {session.Engine}/{session.Shape}: 실제 Zone 단일 보조 인덱스 — [{string.Join(", ", actual)}]");
        return new JObject { ["Passed"] = ok, ["Expected"] = expected, ["Actual"] = new JArray(actual) };
    }

    static JArray CheckCooldown(string label, HotPathSession session, CanonicalDataSet canonical)
    {
        var zero = canonical.Runtime.Skills.FirstOrDefault(s => s.RemainingCooldown == 0);
        var one = canonical.Runtime.Skills.FirstOrDefault(s => s.RemainingCooldown == 1);
        if (zero == null || one == null)
            throw new InvalidOperationException("H07 회귀 검증에 필요한 쿨다운 0 및 1인 SkillState가 없음");

        var checks = new JArray();
        var result = new HotResult();
        var sqlite = session as SqliteSessionBase;
        void Replay(string name, int entityId, int skillId, int expectedStatus, int expectedValue, long expectedChanges)
        {
            long? before = sqlite?.TotalChanges;
            var command = new HotCommand { Op = HotOp.H07, EntityId = entityId, Key = skillId };
            session.Execute(in command, null, result);
            long? changes = sqlite?.TotalChanges - before;
            bool ok = result.Status == expectedStatus && result.V0 == expectedValue && (!changes.HasValue || changes.Value == expectedChanges);
            Check(ok, $"{label} {session.Engine}/{session.Shape}: H07 {name} — status={result.Status}, cooldown={result.V0}" +
                (changes.HasValue ? $", SQLite 변경 행={changes.Value} (기대 {expectedChanges})" : ""));
            checks.Add(new JObject
            {
                ["Case"] = name, ["Passed"] = ok, ["EntityId"] = entityId, ["SkillId"] = skillId,
                ["ExpectedStatus"] = expectedStatus, ["Status"] = result.Status, ["ExpectedCooldown"] = expectedValue, ["Cooldown"] = result.V0,
                ["SQLiteChangedRows"] = changes.HasValue ? (JToken)changes.Value : JValue.CreateNull(),
                ["ExpectedSQLiteChangedRows"] = changes.HasValue ? (JToken)expectedChanges : JValue.CreateNull(),
            });
        }
        Replay("ExistingZero", zero.EntityId, zero.SkillId, HotCode.Ok, 0, 0);
        Replay("OneToZero", one.EntityId, one.SkillId, HotCode.Ok, 0, 1);
        Replay("RepeatZero", one.EntityId, one.SkillId, HotCode.Ok, 0, 0);
        int missingSkillId = canonical.Master.SkillDefinitions.Max(s => s.SkillId) + 1;
        Replay("MissingSkill", one.EntityId, missingSkillId, HotCode.NotFound, 0, 0);
        return checks;
    }

    /// <summary>
    /// 정합성 전용 경계 fixture: 발행 데이터(RuntimeDefaultV1·FixedV1)에 없는 비장착, 효과 없는 장착 무기, HP 0, 즉시 만료 상태를
    /// 발행 Canonical 복제본에 만들고, 기존 여섯 Format Builder로 보고 경로 아래 임시 파일에 쓴 뒤 같은 재생·대조를 한다. 원본 발행물은 건드리지 않는다.
    /// </summary>
    static JObject RunEdgeFixture(string sourceLabel, string datasetId, string scratch, CanonicalDataSet published, List<HotOp> ops, int warmup, int measure, int batch)
    {
        string label = sourceLabel + "+EdgeFixture";
        Log($"[Phase4] ===== {label} (정합성 전용, 측정값은 비교 대상 아님)");
        var rt = CanonicalClone.Runtime(published.Runtime);
        var mains = rt.Equipment.Where(e => e.SlotType == SlotType.MainHand).OrderBy(e => e.EntityId).ToList();
        if (mains.Count < 2 || rt.Statuses.Count == 0) throw new InvalidOperationException($"{label}: fixture를 만들 장착·상태 데이터 부족");
        var unequipped = mains[0];
        rt.Equipment.Remove(unequipped);
        int strippedItem = rt.Inventory.First(i => i.InstanceId == mains[1].InstanceId).ItemId;
        var m = published.Master;
        var input = new MasterDataInput();
        input.CharacterDefinitions.AddRange(m.CharacterDefinitions); input.ItemDefinitions.AddRange(m.ItemDefinitions); input.ZoneDefinitions.AddRange(m.ZoneDefinitions);
        input.ItemTags.AddRange(m.ItemTags); input.StatusDefinitions.AddRange(m.StatusDefinitions); input.EffectDefinitions.AddRange(m.EffectDefinitions);
        input.ItemEffectLinks.AddRange(m.ItemEffectLinks.Where(l => l.ItemId != strippedItem));
        input.SkillDefinitions.AddRange(m.SkillDefinitions); input.SkillEffectLinks.AddRange(m.SkillEffectLinks); input.QuestDefinitions.AddRange(m.QuestDefinitions);
        input.QuestRewards.AddRange(m.QuestRewards); input.LootTableEntries.AddRange(m.LootTableEntries);
        var dead = rt.Entities.OrderBy(e => e.EntityId).First(e => e.EntityId != unequipped.EntityId && e.EntityId != mains[1].EntityId && e.CurrentHp > 0);
        dead.CurrentHp = 0; dead.IsAlive = false;
        var expiring = rt.Statuses.OrderBy(x => x.InstanceId).First();
        expiring.RemainingTicks = 1;
        var fixture = new CanonicalDataSet(published.Complexity, new MasterData(input), rt);
        var issues = CanonicalStateValidator.Validate(fixture);
        Check(issues.Count == 0, $"{label}: fixture 검증기 이슈 0 (비장착 Entity {unequipped.EntityId}, 효과 제거 Item {strippedItem}, HP 0 Entity {dead.EntityId}, 1틱 Status {expiring.InstanceId})");
        string hash = CanonicalStateHash.Compute(fixture);

        string dir = Path.Combine(runDir, "edge-fixture", published.Complexity.ToString());
        Directory.CreateDirectory(dir);
        var paths = new Dictionary<(V2StorageFormat, DataShape), string>();
        var builders = new Dictionary<(V2StorageFormat, DataShape), IV2FormatBuilder>
        {
            [(V2StorageFormat.SQLite, DataShape.Relational)] = new SqliteV2FormatBuilder(),
            [(V2StorageFormat.SQLite, DataShape.Document)] = new SqliteDocumentV2FormatBuilder(),
            [(V2StorageFormat.SQLite, DataShape.Sparse)] = new SqliteSparseV2FormatBuilder(),
            [(V2StorageFormat.LiteDB, DataShape.Relational)] = new LiteDbRelationalV2FormatBuilder(),
            [(V2StorageFormat.LiteDB, DataShape.Document)] = new LiteDbV2FormatBuilder(),
            [(V2StorageFormat.LiteDB, DataShape.Sparse)] = new LiteDbSparseV2FormatBuilder(),
        };
        foreach (var kv in builders)
        {
            var (format, shape) = kv.Key;
            string path = Path.Combine(dir, $"{format}_{shape}.db");
            var header = new V2ArtifactHeader
            {
                DatasetId = datasetId, CanonicalStateHash = hash, SchemaVersion = CanonicalDataSet.SchemaVersion,
                GeneratorVersion = CanonicalDataGenerator.GeneratorVersion, HashFormatVersion = CanonicalStateHash.FormatVersion,
                StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion, Complexity = published.Complexity.ToString(),
                Shape = shape.ToString(), Format = V2DatasetPath.FormatName(format),
            };
            kv.Value.Write(fixture, header, path, System.Threading.CancellationToken.None, null);
            string readBack = CanonicalStateHash.Compute(kv.Value.Read(path).Data);
            Check(readBack == hash, $"{label} {format}/{shape}: fixture 쓰기·재개방 해시 일치");
            paths[kv.Key] = path;
        }
        var result = new JObject
        {
            ["Kind"] = "EdgeFixture", ["Scale"] = "S100", ["Complexity"] = published.Complexity.ToString(), ["Distribution"] = "FixedV1 + 경계 변형",
            ["DatasetId"] = datasetId + " (fixture)", ["InitialCanonicalHash"] = hash, ["FixtureDirectory"] = dir,
            ["Mutations"] = $"MainHand 제거 Entity {unequipped.EntityId}; ItemEffectLink 제거 Item {strippedItem} (Entity {mains[1].EntityId} 장착); HP 0 Entity {dead.EntityId}; RemainingTicks 1 Status {expiring.InstanceId}",
            ["SourcesPreserved"] = "N/A (fixture)",
        };
        RunEngines(result, label, scratch, fixture, hash, paths, ops, warmup, measure, batch);
        return result;
    }

    // ---------------- 연산 ----------------

    sealed class Replay
    {
        public List<int[]> Warmup = new List<int[]>(), Measure = new List<int[]>();
        public double[] DurationsMs;
        public long AllocatedBytes;
        public int Gc0, Gc1, Gc2;
        public double HydrationMs, PrepareMs, ExportMs;
        public long WorkingSet, PrivateBytes, ManagedHeapBefore, ManagedHeapAfter;
        public string FinalHash;
        public int ValidatorIssues, AtomicChecks, CounterResets;
        public readonly List<string> Errors = new List<string>();
    }

    static JArray RunOp(string label, string scratch, CanonicalDataSet canonical, HotOp op, List<EngineSpec> engines, int warmup, int measure, int batch)
    {
        var rows = new JArray();
        var workload = HotWorkload.Create(canonical, op, warmup, measure, batch);
        Replay expected = null;
        JObject coverage = null;
        foreach (var e in engines)
        {
            var row = new JObject { ["Op"] = op.ToString(), ["Title"] = HotOps.Title(op), ["Engine"] = e.Engine, ["Shape"] = e.Shape };
            Replay run;
            try
            {
                run = Execute(e, workload, scratch);
            }
            catch (Exception ex)
            {
                Check(false, $"{label} {op} {e.Engine}/{e.Shape}: 실행 예외 — {ex.GetType().Name}: {ex.Message}");
                row["Status"] = "Failed";
                row["Error"] = ex.ToString();
                rows.Add(row);
                if (expected == null) return rows; // 기준 없이 대조할 수 없음
                continue;
            }

            var problems = new List<string>(run.Errors);
            if (run.ValidatorIssues != 0) problems.Add($"최종 상태 검증기 이슈 {run.ValidatorIssues}건");
            if (expected == null)
            {
                expected = run;
                coverage = Coverage(op, workload, run, problems);
            }
            else
            {
                Compare("워밍업", workload.Warmup, expected.Warmup, run.Warmup, problems);
                Compare("측정", workload.Measure, expected.Measure, run.Measure, problems);
                if (run.FinalHash != expected.FinalHash) problems.Add($"최종 Canonical 해시 불일치 {Short(run.FinalHash)} ≠ 기준 {Short(expected.FinalHash)}");
            }
            bool ok = problems.Count == 0;
            var metrics = Metrics(op, workload, run);
            Check(ok, $"{label} {op} {e.Engine}/{e.Shape}: 결과·최종 해시 기준 일치 — avg {metrics.Value<double>("AverageMs"):F4}ms, p99 {metrics.Value<double>("P99Ms"):F4}ms, {FormatBytes(metrics["ManagedBytesPerOp"])}/op" + (ok ? "" : " — " + string.Join("; ", problems.Take(3))));
            row["Status"] = ok ? "Passed" : "Failed";
            row["Problems"] = new JArray(problems.Take(20));
            row["FinalHash"] = run.FinalHash;
            row["ExpectedFinalHash"] = expected.FinalHash;
            row["Metrics"] = metrics;
            if (ReferenceEquals(run, expected)) row["Coverage"] = coverage;
            rows.Add(row);
        }
        return rows;
    }

    static Replay Execute(EngineSpec engine, HotWorkload w, string scratch)
    {
        var run = new Replay();
        var r = new HotResult();
        var probe = new HotResult();

        // 워밍업: 결과를 기록하고, 롤백 명령마다 실행 전후 상태를 비교해 원자적 복구를 확인한다.
        using (var s = engine.Create())
        {
            for (int i = 0; i < w.Warmup.Length; i++)
            {
                var c = w.Warmup[i];
                var before = Capture(s, c, w, probe);
                s.Execute(in c, w, r);
                run.Warmup.Add(Snapshot(r));
                if (r.Status == HotCode.RolledBack && (c.Op == HotOp.H08 || c.Op == HotOp.H10))
                {
                    var after = Capture(s, c, w, probe);
                    if (!before.SequenceEqual(after)) run.Errors.Add($"워밍업 #{i} {c.Op}: 롤백 후 상태가 실행 전과 다름 (원자성 위반)");
                    else run.AtomicChecks++;
                }
            }
        }

        // 워밍업 뒤 모든 비교군을 같은 초기 상태로 복원: 세션을 해제하고 원본에서 다시 적재한다.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using (var s = engine.Create())
        {
            run.HydrationMs = s.HydrationMs;
            run.PrepareMs = s.PrepareMs;
            (run.WorkingSet, run.PrivateBytes) = ProcessMemory();
            var store = new List<int>(w.Measure.Length * 256);
            var offsets = new int[w.Measure.Length + 1];
            var ticks = new long[w.Measure.Length];
            long allocated = 0;
            run.ManagedHeapBefore = GC.GetTotalMemory(false);
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            for (int i = 0; i < w.Measure.Length; i++)
            {
                long a0 = Allocated();
                long t0 = Stopwatch.GetTimestamp();
                s.Execute(in w.Measure[i], w, r);
                long t1 = Stopwatch.GetTimestamp();
                long a1 = Allocated();
                ticks[i] = t1 - t0;
                if (a1 < a0) run.CounterResets++; else allocated += a1 - a0;
                offsets[i] = store.Count;
                r.AppendTo(store);
            }
            offsets[w.Measure.Length] = store.Count;
            run.Gc0 = GC.CollectionCount(0) - g0; run.Gc1 = GC.CollectionCount(1) - g1; run.Gc2 = GC.CollectionCount(2) - g2;
            run.ManagedHeapAfter = GC.GetTotalMemory(false);
            run.AllocatedBytes = allocated;
            run.DurationsMs = ticks.Select(t => t * 1000.0 / Stopwatch.Frequency).ToArray();
            for (int i = 0; i < w.Measure.Length; i++)
                run.Measure.Add(store.GetRange(offsets[i], offsets[i + 1] - offsets[i]).ToArray());

            // 최종 상태 검증 (측정 밖).
            var sw = Stopwatch.StartNew();
            var state = s.ExportState(scratch);
            run.FinalHash = CanonicalStateHash.Compute(state);
            run.ValidatorIssues = CanonicalStateValidator.Validate(state).Count;
            sw.Stop();
            run.ExportMs = sw.Elapsed.TotalMilliseconds;
        }
        return run;
    }

    /// <summary>H08: 배치 Entity의 좌표, H10: 대상 Entity의 전투 스탯과 상태 남은 틱 (측정 밖 검증용).</summary>
    static List<long> Capture(HotPathSession s, in HotCommand c, HotWorkload w, HotResult probe)
    {
        var values = new List<long>();
        if (c.Op == HotOp.H08)
        {
            for (int i = 0; i < w.BatchSize; i++)
            {
                bool has = s.PeekPosition(w.BatchIds[c.BatchStart + i], out float x, out float y);
                values.Add(has ? 1 : 0); values.Add(BitConverter.SingleToInt32Bits(x)); values.Add(BitConverter.SingleToInt32Bits(y));
            }
        }
        else if (c.Op == HotOp.H10)
        {
            var stats = new HotCommand { Op = HotOp.H04, EntityId = c.EntityId };
            s.Execute(in stats, w, probe);
            values.Add(probe.Status); values.Add(probe.V1); values.Add(probe.V7);
            bool has = s.PeekStatus(c.EntityId, c.Key, out int remaining);
            values.Add(has ? 1 : 0); values.Add(remaining);
        }
        return values;
    }

    static int[] Snapshot(HotResult r)
    {
        var list = new List<int>(HotResult.ScalarCount + 1 + r.Items.Count);
        r.AppendTo(list);
        return list.ToArray();
    }

    static void Compare(string phase, HotCommand[] commands, List<int[]> expected, List<int[]> actual, List<string> problems)
    {
        if (expected.Count != actual.Count) { problems.Add($"{phase} 결과 수 {actual.Count} ≠ {expected.Count}"); return; }
        int mismatches = 0;
        for (int i = 0; i < expected.Count; i++)
        {
            if (expected[i].SequenceEqual(actual[i])) continue;
            if (mismatches++ < 3)
                problems.Add($"{phase} #{i} ({commands[i].Op} Entity {commands[i].EntityId}, Key {commands[i].Key}) 결과 [{string.Join(",", actual[i])}] ≠ 기준 [{string.Join(",", expected[i])}]");
        }
        if (mismatches > 3) problems.Add($"{phase} 불일치 총 {mismatches}건");
    }

    // ---------------- 경계 사례 커버리지 ----------------

    static JObject Coverage(HotOp op, HotWorkload w, Replay baseline, List<string> problems)
    {
        var names = HotOps.Categories(op);
        var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var categories = new int[names.Length];
        void Count(HotCommand c, int[] res)
        {
            categories[c.Category]++;
            string o = Outcome(op, c, res);
            outcomes[o] = outcomes.TryGetValue(o, out int n) ? n + 1 : 1;
        }
        for (int i = 0; i < w.Warmup.Length; i++) Count(w.Warmup[i], baseline.Warmup[i]);
        for (int i = 0; i < w.Measure.Length; i++) Count(w.Measure[i], baseline.Measure[i]);

        var required = new List<string>();
        bool Avail(int c) => w.CategoryAvailable[c];
        switch (op)
        {
            case HotOp.H01: case HotOp.H04: required.AddRange(new[] { "Found", "NotFound" }); break;
            case HotOp.H02: required.AddRange(new[] { "Alive", "Killed", "DeadStaysZero", "NotFound" }); break;
            case HotOp.H03: required.AddRange(new[] { "Updated", "NotFound" }); break;
            case HotOp.H05:
                required.Add("NotFound");
                if (Avail(0)) required.Add("Effects");
                if (Avail(1)) required.Add("NoEffects");
                if (Avail(2)) required.Add("NotEquipped");
                break;
            case HotOp.H06:
                required.Add("NotFound");
                if (Avail(0)) required.Add("Decrement");
                if (Avail(1)) required.Add("Expired");
                break;
            case HotOp.H07:
                required.Add("NotFound");
                if (Avail(0)) required.Add("Decrement");
                if (Avail(1)) required.Add("ZeroStaysZero");
                break;
            case HotOp.H08: required.AddRange(new[] { "Committed", "RolledBack" }); break;
            case HotOp.H09: required.AddRange(new[] { "NonEmpty", "Empty", "BoundaryHit" }); break;
            case HotOp.H10:
                required.AddRange(new[] { "Committed", "RolledBack" });
                if (Avail(1)) required.Add("CommittedExpired");
                break;
        }
        var missing = required.Where(x => !outcomes.ContainsKey(x)).ToList();
        if (missing.Count > 0) problems.Add($"경계 사례 미포함: [{string.Join(", ", missing)}]");
        if (op == HotOp.H08 || op == HotOp.H10)
        {
            if (baseline.AtomicChecks == 0) problems.Add("워밍업에서 원자적 복구 확인 0건");
        }
        var cat = new JObject();
        for (int c = 0; c < names.Length; c++) cat[names[c]] = w.CategoryAvailable[c] ? (JToken)categories[c] : "Unavailable(data)";
        return new JObject
        {
            ["Categories"] = cat,
            ["Outcomes"] = JObject.FromObject(outcomes),
            ["Required"] = new JArray(required),
            ["Missing"] = new JArray(missing),
            ["WarmupAtomicRollbackChecks"] = baseline.AtomicChecks,
        };
    }

    static string Outcome(HotOp op, HotCommand c, int[] res)
    {
        int status = res[0], v0 = res[1], v1 = res[2], v3 = res[4], items = res[HotResult.ScalarCount];
        switch (op)
        {
            case HotOp.H01: case HotOp.H04: return status == HotCode.Ok ? "Found" : "NotFound";
            case HotOp.H02: return status != HotCode.Ok ? "NotFound" : c.Category == 2 && v0 == 0 ? "DeadStaysZero" : v1 == 1 ? "Alive" : "Killed";
            case HotOp.H03: return status == HotCode.Ok ? "Updated" : "NotFound";
            case HotOp.H05: return status == HotCode.NotFound ? "NotFound" : status == HotCode.NotEquipped ? "NotEquipped" : items > 0 ? "Effects" : "NoEffects";
            case HotOp.H06: return status == HotCode.NotFound ? "NotFound" : status == HotCode.Expired ? "Expired" : "Decrement";
            case HotOp.H07: return status == HotCode.NotFound ? "NotFound" : c.Category == 1 && v0 == 0 ? "ZeroStaysZero" : "Decrement";
            case HotOp.H08: return status == HotCode.RolledBack ? "RolledBack" : "Committed";
            case HotOp.H09:
                if (items == 0) return "Empty";
                return c.Category == 1 || c.Category == 2 ? "BoundaryHit" : "NonEmpty";
            default: return status == HotCode.RolledBack ? "RolledBack" : v3 == HotCode.Expired ? "CommittedExpired" : "Committed";
        }
    }

    // ---------------- 지표 ----------------

    static JObject Metrics(HotOp op, HotWorkload w, Replay run)
    {
        var sorted = run.DurationsMs.OrderBy(x => x).ToArray();
        double total = sorted.Sum();
        int n = sorted.Length;
        double P(double q) => sorted[Math.Max(0, (int)Math.Ceiling(q * n) - 1)];
        int committed = run.Measure.Count(x => x[0] == HotCode.Ok);
        int rolledBack = run.Measure.Count(x => x[0] == HotCode.RolledBack);
        var m = new JObject
        {
            ["WarmupIterations"] = w.Warmup.Length,
            ["MeasuredIterations"] = n,
            ["BatchSize"] = op == HotOp.H08 ? w.BatchSize : 1,
            ["AverageMs"] = total / n,
            ["MedianMs"] = n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2,
            ["P95Ms"] = P(0.95),
            ["P99Ms"] = P(0.99),
            ["MaxMs"] = sorted[n - 1],
            ["MinMs"] = sorted[0],
            ["TotalMs"] = total,
            ["OperationsPerSecond"] = total > 0 ? n / (total / 1000.0) : 0,
            ["ManagedBytesPerOp"] = AllocPerOp(run, n),
            ["ManagedBytesTotal"] = ExactAlloc && run.CounterResets == 0 ? (JToken)run.AllocatedBytes : "Unavailable",
            ["ManagedBytesMethod"] = AllocMethod(run),
            ["GCGen0"] = run.Gc0, ["GCGen1"] = run.Gc1, ["GCGen2"] = run.Gc2,
            ["ManagedHeapBefore"] = run.ManagedHeapBefore, ["ManagedHeapAfter"] = run.ManagedHeapAfter,
            ["ProcessWorkingSetAfterLoad"] = run.WorkingSet, ["ProcessPrivateBytesAfterLoad"] = run.PrivateBytes,
            ["HydrationMs"] = run.HydrationMs, ["PrepareMs"] = run.PrepareMs, ["FinalVerifyMs"] = run.ExportMs,
            ["FrameBudgetShareP99Reference"] = P(0.99) / FrameBudgetMs,
        };
        if (op == HotOp.H08)
        {
            m["CommittedBatches"] = committed;
            m["RolledBackBatches"] = rolledBack;
            m["EntityUpdatesCommitted"] = committed * w.BatchSize;
            m["EntityUpdatesPerSecond"] = total > 0 ? committed * w.BatchSize / (total / 1000.0) : 0;
        }
        else if (op == HotOp.H10)
        {
            m["Committed"] = committed;
            m["RolledBack"] = rolledBack;
        }
        return m;
    }

    static JToken AllocPerOp(Replay run, int n)
    {
        if (ExactAlloc) return run.CounterResets == 0 ? (JToken)((double)run.AllocatedBytes / n) : "Unavailable (카운터 재설정)";
        return "Unavailable";
    }

    static string AllocMethod(Replay run) =>
        allocCounterAvailable ? "GC.GetAllocatedBytesForCurrentThread (명령 호출 구간 합계)" :
        recorderAvailable ? "ProfilerRecorder GC Allocated In Frame (명령 호출 구간 합계, 프로세스 전체)" : "Unavailable";

    // ---------------- 환경·보고 ----------------

    static JObject CaptureEnvironment(Dictionary<string, string> args, string inputRoot, int warmup, int measure, int batch, string source)
    {
        long a = GC.GetAllocatedBytesForCurrentThread();
        var buffer = new byte[1 << 20];
        long b = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(buffer);
        allocCounterAvailable = b - a >= 1 << 20;
        Log($"[Phase4] GC.GetAllocatedBytesForCurrentThread 자체 점검: 1MiB 할당 → {b - a} bytes ({(allocCounterAvailable ? "사용" : "Unity Mono 미지원")})");
        if (!allocCounterAvailable)
        {
            if (gcRecorder.Valid) gcRecorder.Dispose();
            gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
            long r0 = gcRecorder.CurrentValue;
            var probe = new byte[1 << 20];
            long r1 = gcRecorder.CurrentValue;
            GC.KeepAlive(probe);
            // 프로세스 전체 관리 할당 카운터라 Editor 다른 스레드의 할당이 섞일 수 있다: 빈 구간 1000개로 잡음 하한을 기록한다.
            long noise = 0;
            for (int i = 0; i < 1000; i++) { long n0 = gcRecorder.CurrentValue; long n1 = gcRecorder.CurrentValue; noise += Math.Max(0, n1 - n0); }
            recorderNoisePer1000 = noise;
            recorderAvailable = gcRecorder.Valid && r1 - r0 >= 1 << 20 && r1 - r0 <= (1 << 20) + (256 << 10);
            Log($"[Phase4] ProfilerRecorder \"GC Allocated In Frame\" 자체 점검: 1MiB 할당 → {r1 - r0} bytes, 빈 구간 1000개 합계 {noise} bytes ({(recorderAvailable ? "사용" : "사용 불가")})");
        }

        Check(ExactAlloc, "관리 할당 카운터 확보 (명령 호출 구간 단위)");

        string sqliteVersion, jsonProbe;
        using (var db = new SQLiteConnection(":memory:"))
        {
            sqliteVersion = db.ExecuteScalar<string>("SELECT sqlite_version()");
            double v = 0.1f;
            string text = db.ExecuteScalar<string>("SELECT json_set('{}', '$.x', ?)", v);
            var parsed = JObject.Parse(text)["x"].Value<double>();
            double grid = -557.5625;
            string gridText = db.ExecuteScalar<string>("SELECT json_set('{}', '$.x', ?)", grid);
            bool gridOk = JObject.Parse(gridText)["x"].Value<double>() == grid;
            jsonProbe = $"(double)0.1f → {text} (왕복 {(parsed == v ? "정확" : "손실")}), 1/16 격자 {grid} → {gridText} ({(gridOk ? "정확" : "손실")})";
            Check(gridOk, "SQLite JSON REAL: Hot-Path 1/16 격자 좌표의 json_set 왕복 정확");
        }
        Log("[Phase4] SQLite JSON REAL 렌더링: " + jsonProbe);
        var (ws, pv) = ProcessMemory();
        return new JObject
        {
            ["RunId"] = runId,
            ["Source"] = source,
            ["StartedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["UnityVersion"] = Application.unityVersion,
            ["BatchMode"] = Application.isBatchMode,
            ["ScriptingRuntime"] = Environment.Version.ToString(),
            ["OS"] = SystemInfo.operatingSystem,
            ["Cpu"] = SystemInfo.processorType,
            ["CpuCount"] = SystemInfo.processorCount,
            ["SystemMemoryMB"] = SystemInfo.systemMemorySize,
            ["Pid"] = Process.GetCurrentProcess().Id,
            ["StopwatchFrequency"] = Stopwatch.Frequency,
            ["StopwatchHighResolution"] = Stopwatch.IsHighResolution,
            ["SqliteVersion"] = sqliteVersion,
            ["SqliteNetVersion"] = typeof(SQLiteConnection).Assembly.GetName().Version.ToString(),
            ["SQLitePCLRawVersion"] = typeof(SQLitePCL.raw).Assembly.GetName().Version.ToString(),
            ["LiteDbVersion"] = typeof(LiteDatabase).Assembly.GetName().Version.ToString(),
            ["SqliteJsonRealProbe"] = jsonProbe,
            ["AllocationCounter"] = allocCounterAvailable ? "GC.GetAllocatedBytesForCurrentThread" : recorderAvailable ? $"ProfilerRecorder(Memory, \"GC Allocated In Frame\"), 명령 호출 구간 합계. 프로세스 전체 카운터(빈 구간 1000개 잡음 {recorderNoisePer1000} bytes). GetAllocatedBytesForCurrentThread는 Unity Mono에서 0" : "Unavailable",
            ["ProcessMemoryApi"] = "K32GetProcessMemoryInfo WorkingSetSize/PrivateUsage",
            ["ProcessWorkingSetAtStart"] = ws,
            ["ProcessPrivateBytesAtStart"] = pv,
            ["InputRoot"] = inputRoot,
            ["Seed"] = Seed,
            ["MasterProfile"] = "RuntimeDefaultV1",
            ["Distribution"] = "FixedV1",
            ["WorkloadSeed"] = HotWorkload.WorkloadSeed,
            ["Warmup"] = warmup,
            ["Measure"] = measure,
            ["BatchSize"] = batch,
            ["IndexProfile"] = HotPathSession.IndexProfile + ": PK + Transform(zone_id) 단일 보조 인덱스 (SQLite 일반·식 인덱스, LiteDB EnsureIndex, C# Zone 인덱스), X·Y는 후보 범위 필터",
            ["CooldownWritePolicy"] = "H07: 조회 후 양수만 감소·갱신, 0은 읽기만, 없는 키는 NotFound",
            ["TransactionProfile"] = "단건 연산 Single(자동 커밋), H08 Batch16, H10 2단계 트랜잭션",
            ["RestoreBetweenWarmupAndMeasure"] = "세션 해제 후 원본에서 재적재",
            ["Arguments"] = JObject.FromObject(args),
        };
    }

    static string Markdown(JObject report)
    {
        var sb = new StringBuilder();
        var env = (JObject)report["Environment"];
        sb.AppendLine($"# Phase 4 연구 B Hot-Path 검증 보고 ({report["RunId"]})");
        sb.AppendLine();
        sb.AppendLine($"- 결과: 통과 {report["Passed"]}, 실패 {report["Failed"]}");
        sb.AppendLine($"- 환경: Unity {env["UnityVersion"]}, {env["OS"]}, {env["Cpu"]} × {env["CpuCount"]}, RAM {env["SystemMemoryMB"]}MB, SQLite {env["SqliteVersion"]}, sqlite-net {env["SqliteNetVersion"]}, LiteDB {env["LiteDbVersion"]}");
        sb.AppendLine($"- 입력: Seed {env["Seed"]}, {env["MasterProfile"]}, {env["Distribution"]}, WorkloadSeed {env["WorkloadSeed"]}, 워밍업 {env["Warmup"]}, 측정 {env["Measure"]}, 배치 {env["BatchSize"]}");
        sb.AppendLine($"- 인덱스: {env["IndexProfile"]}; 트랜잭션: {env["TransactionProfile"]}; 복원: {env["RestoreBetweenWarmupAndMeasure"]}");
        sb.AppendLine($"- 관리 할당 측정: {env["AllocationCounter"]}; SQLite JSON REAL: {env["SqliteJsonRealProbe"]}");
        sb.AppendLine($"- {report["Note"]}");
        foreach (JObject d in (JArray)report["Datasets"])
        {
            sb.AppendLine();
            sb.AppendLine($"## [{d["Kind"]}] {d["Scale"]} / {d["Complexity"]} / {d["Distribution"]} — `{d["DatasetId"]}`");
            sb.AppendLine();
            if (d["Mutations"] != null) { sb.AppendLine($"정합성 전용 fixture (측정값은 비교 대상이 아님). 변형: {d["Mutations"]}. 파일: `{d["FixtureDirectory"]}`"); sb.AppendLine(); }
            sb.AppendLine($"초기 Canonical 해시 `{d["InitialCanonicalHash"]}`, 원본 보존 {d["SourcesPreserved"]}");
            sb.AppendLine();
            sb.AppendLine("| 엔진 | Shape | 적재 ms | 준비 ms | 초기 상태 |");
            sb.AppendLine("| --- | --- | ---: | ---: | --- |");
            foreach (JObject i in (JArray)d["InitialLoad"])
                sb.AppendLine($"| {i["Engine"]} | {i["Shape"]} | {Num(i["HydrationMs"], "F2")} | {Num(i["PrepareMs"], "F2")} | {(i["Error"] != null ? "실패" : i.Value<int>("ValidatorIssues") == 0 && (string)i["Hash"] == (string)d["InitialCanonicalHash"] ? "일치" : "불일치")} |");
            sb.AppendLine();
            sb.AppendLine("| 연산 | 엔진 | Shape | 상태 | 평균 ms | 중앙 ms | P95 ms | P99 ms | 최대 ms | ops/s | B/op | GC0/1/2 | P99 예산 점유(참고) |");
            sb.AppendLine("| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |");
            foreach (JObject o in (JArray)d["Operations"])
            {
                var m = o["Metrics"] as JObject;
                if (m == null)
                {
                    sb.AppendLine($"| {o["Op"]} | {o["Engine"]} | {o["Shape"]} | {o["Status"]} | | | | | | | | | |");
                    continue;
                }
                sb.AppendLine($"| {o["Op"]} | {o["Engine"]} | {o["Shape"]} | {o["Status"]} | {Num(m["AverageMs"], "F4")} | {Num(m["MedianMs"], "F4")} | {Num(m["P95Ms"], "F4")} | {Num(m["P99Ms"], "F4")} | {Num(m["MaxMs"], "F4")} | {Num(m["OperationsPerSecond"], "F0")} | {FormatBytes(m["ManagedBytesPerOp"])} | {m["GCGen0"]}/{m["GCGen1"]}/{m["GCGen2"]} | {Num(m["FrameBudgetShareP99Reference"], "P2")} |");
            }
            var batches = ((JArray)d["Operations"]).OfType<JObject>().Where(o => (string)o["Op"] == "H08" && o["Metrics"] is JObject).ToList();
            if (batches.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("H08 배치 처리량 (명령 1건 = Entity 16개 원자 갱신):");
                sb.AppendLine();
                sb.AppendLine("| 엔진 | Shape | 커밋 배치 | 롤백 배치 | 커밋 Entity 갱신 | Entity 갱신/s |");
                sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: |");
                foreach (var o in batches)
                {
                    var m = (JObject)o["Metrics"];
                    sb.AppendLine($"| {o["Engine"]} | {o["Shape"]} | {m["CommittedBatches"]} | {m["RolledBackBatches"]} | {m["EntityUpdatesCommitted"]} | {Num(m["EntityUpdatesPerSecond"], "F0")} |");
                }
            }
            var coverage = ((JArray)d["Operations"]).OfType<JObject>().Where(o => o["Coverage"] != null).ToList();
            if (coverage.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("경계 사례 (기준 C# 결과 기준, 워밍업+측정):");
                sb.AppendLine();
                foreach (var o in coverage)
                    sb.AppendLine($"- {o["Op"]}: {o["Coverage"]["Outcomes"].ToString(Formatting.None)}; 미포함 {o["Coverage"]["Missing"].ToString(Formatting.None)}");
            }
            var failures = ((JArray)d["Operations"]).OfType<JObject>().Where(o => (string)o["Status"] == "Failed").ToList();
            if (failures.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("실패:");
                foreach (var o in failures) sb.AppendLine($"- {o["Op"]} {o["Engine"]}/{o["Shape"]}: {(o["Problems"] ?? o["Error"])?.ToString(Formatting.None)}");
            }
        }
        return sb.ToString();
    }

    static string Num(JToken t, string format) => t == null || t.Type == JTokenType.Null ? "-" : t.Type == JTokenType.String ? (string)t : t.Value<double>().ToString(format, CultureInfo.InvariantCulture);

    static string FormatBytes(JToken t) => t == null ? "-" : t.Type == JTokenType.String ? (string)t : t.Value<double>().ToString("F0", CultureInfo.InvariantCulture);

    // ---------------- 공통 ----------------

    static void Check(bool condition, string message)
    {
        if (condition) passed++; else failed++;
        Log((condition ? "  [PASS] " : "  [FAIL] ") + message);
    }

    static void Log(string line)
    {
        log.AppendLine(line);
        if (logPath != null) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    static string Short(string hash) => hash == null ? "null" : hash.Substring(0, Math.Min(12, hash.Length));

    static Dictionary<string, string> Args()
    {
        var a = Environment.GetCommandLineArgs();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < a.Length - 1; i++)
            if (a[i].StartsWith("-sme4", StringComparison.OrdinalIgnoreCase)) map[a[i].Substring(5)] = a[i + 1];
        return map;
    }

    static string Arg(Dictionary<string, string> a, string key, string fallback) => a.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    static List<T> Parse<T>(string csv) where T : struct
    {
        var list = new List<T>();
        foreach (var part in csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = part.Trim();
            if (!Enum.TryParse(p, false, out T v) || !Enum.IsDefined(typeof(T), v) || int.TryParse(p, out _))
                throw new ArgumentException($"{typeof(T).Name} 값 '{p}' 해석 불가");
            if (!list.Contains(v)) list.Add(v);
        }
        if (list.Count == 0) throw new ArgumentException($"{typeof(T).Name} 선택이 비어 있음");
        return list;
    }

    static int PositiveInt(string s, string name, bool allowZero = false)
    {
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < (allowZero ? 0 : 1) || v > 1_000_000)
            throw new ArgumentException($"-sme4{name} 값 '{s}'이 올바르지 않음");
        return v;
    }

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    static bool IsInside(string root, string path)
    {
        string r = Full(root) + Path.DirectorySeparatorChar;
        string p = Full(path) + Path.DirectorySeparatorChar;
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    static bool Overlaps(string a, string b) => IsInside(a, b) || IsInside(b, a);

    static string Sha256(string path)
    {
        using (var sha = SHA256.Create())
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessMemoryCountersEx
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
            QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCountersEx counters, uint size);

    /// <summary>Unity Mono의 Process.WorkingSet64가 0이므로 같은 PID의 OS 카운터를 읽는다. 실패 시 -1 (측정 불가).</summary>
    static (long WorkingSet, long Private) ProcessMemory()
    {
        try
        {
            var c = new ProcessMemoryCountersEx { cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>() };
            using (var p = Process.GetCurrentProcess())
                if (K32GetProcessMemoryInfo(p.Handle, out c, c.cb)) return ((long)c.WorkingSetSize.ToUInt64(), (long)c.PrivateUsage.ToUInt64());
        }
        catch (Exception) { }
        return (-1, -1);
    }
}
