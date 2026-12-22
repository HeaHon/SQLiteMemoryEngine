using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchC;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 6 연구 C 검증 배치. 실행:
///   Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchCPhase6Validation.RunPhase6
///     -sme6InputRoot &lt;V2 발행 루트(읽기 전용)&gt; -sme6ReportRoot &lt;보고 경로&gt; [-sme6Mode Verify|Measure|Both] [-sme6Scales S100] [-sme6Complexities C3_High]
///     [-sme6Engines Collection,SQLiteNative/Relational,...] [-sme6Strategies CSharpDeepCopy,SQLiteSnapshot,SQLiteChangeLog] [-sme6Cases R01,R08,...]
///     [-sme6Depths 1,10] [-sme6Turns 12] [-sme6CommandsPerTurn 10] [-sme6UndoRedoCycles 3] [-sme6BudgetSeconds 600] [-sme6Smoke true] [-sme6Source "..."]
/// 종료 코드: 0 = 선택한 필수 검증 전부 통과, 1 = 실패 존재, 2 = 입력/예외 오류, 3 = 예산 초과·미실행(NotStarted) 항목 존재, 4 = 미구현 전략 선택.
/// </summary>
public static class ResearchCPhase6Validation
{
    const int Seed = 42;
    static int passed, failed, notStarted, timedOut;
    static readonly StringBuilder log = new StringBuilder();
    static string runId, runDir, logPath, scratchRoot;
    static Stopwatch budget;
    static double budgetSeconds;

    static readonly (V2StorageFormat Format, DataShape Shape)[] Stores =
    {
        (V2StorageFormat.SQLite, DataShape.Relational), (V2StorageFormat.SQLite, DataShape.Document), (V2StorageFormat.SQLite, DataShape.Sparse),
        (V2StorageFormat.LiteDB, DataShape.Relational), (V2StorageFormat.LiteDB, DataShape.Document), (V2StorageFormat.LiteDB, DataShape.Sparse),
    };

    sealed class EngineSpec
    {
        public string Engine, Shape; public Func<HotPathSession> Create;
        public string Name => Engine + "/" + Shape;
        public bool IsSqlite => Engine == "SQLiteNative" || Engine == "SQLiteORM";
    }

    sealed class Options
    {
        public string Mode; public HashSet<string> Engines, Cases, Strategies; public int[] Depths; public int Turns, CommandsPerTurn, Cycles; public bool Smoke;
    }

    public static void RunPhase6()
    {
        int exit;
        runId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        budget = Stopwatch.StartNew();
        try
        {
            var args = Args();
            string inputRoot = Full(Arg(args, "InputRoot", null) ?? throw new ArgumentException("-sme6InputRoot 필요"));
            string reportRoot = Full(Arg(args, "ReportRoot", null) ?? throw new ArgumentException("-sme6ReportRoot 필요"));
            string mode = Arg(args, "Mode", "Verify");
            if (mode == "Regression") throw new ArgumentException("Regression은 인프로세스로 지원하지 않음: ResearchBPhase5Validation.RunPhase5 -sme5Mode Regression / RunPhase4를 별도 배치로 실행");
            if (mode != "Verify" && mode != "Measure" && mode != "Both") throw new ArgumentException("-sme6Mode는 Verify|Measure|Both");
            var scales = Parse<DataScale>(Arg(args, "Scales", "S100"));
            var complexities = Parse<DataComplexity>(Arg(args, "Complexities", "C3_High"));
            budgetSeconds = double.Parse(Arg(args, "BudgetSeconds", "600"), CultureInfo.InvariantCulture);
            HashSet<string> Set(string key) => new HashSet<string>(Arg(args, key, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
            var opt = new Options
            {
                Mode = mode, Engines = Set("Engines"), Cases = Set("Cases"), Strategies = Set("Strategies"),
                Depths = Arg(args, "Depths", "1,10").Split(',').Select(int.Parse).ToArray(), Turns = int.Parse(Arg(args, "Turns", "12")),
                CommandsPerTurn = int.Parse(Arg(args, "CommandsPerTurn", "10")), Cycles = int.Parse(Arg(args, "UndoRedoCycles", "3")), Smoke = bool.Parse(Arg(args, "Smoke", "false")),
            };
            if (opt.Depths.Any(d => d < 1)) throw new ArgumentException("HistoryDepth는 1 이상");
            foreach (var s in opt.Strategies) if (!StrategyCatalog.History.Contains(s) && !StrategyCatalog.Uncommitted.Contains(s)) throw new ArgumentException($"알 수 없는 전략 '{s}'");
            string source = Arg(args, "Source", "-");

            if (!Directory.Exists(V2DatasetPath.V2Root(inputRoot))) throw new DirectoryNotFoundException("입력 V2 루트 없음: " + V2DatasetPath.V2Root(inputRoot));
            foreach (var forbidden in new[] { inputRoot, Full(Application.streamingAssetsPath), Full(Application.dataPath) })
                if (Overlaps(forbidden, reportRoot)) throw new ArgumentException($"보고 경로가 보호 경로와 겹침: {reportRoot} ↔ {forbidden}");
            runDir = Path.Combine(reportRoot, runId); Directory.CreateDirectory(runDir);
            logPath = Path.Combine(runDir, "phase6.log"); scratchRoot = Path.Combine(runDir, "scratch");
            Log($"[Phase6] run {runId}, 모드 {mode}, 입력 {inputRoot} (읽기 전용), 보고 {runDir}, 예산 {budgetSeconds}s, 소스 {source}");
            CheckpointHistory.SelfTest(); Log("[Phase6] CheckpointHistory 자체 점검 통과");

            var datasets = new JArray();
            foreach (var scale in scales)
                foreach (var complexity in complexities)
                    datasets.Add(RunDataset(inputRoot, scale, complexity, opt));

            var notImpl = StrategyCatalog.NotImplemented.Where(n => opt.Strategies.Count == 0 || opt.Strategies.Contains(n)).ToList();
            var report = new JObject
            {
                ["RunId"] = runId, ["Mode"] = mode, ["Source"] = source, ["UnityVersion"] = Application.unityVersion, ["Passed"] = passed, ["Failed"] = failed, ["NotStarted"] = notStarted, ["TimedOut"] = timedOut,
                ["ElapsedSeconds"] = budget.Elapsed.TotalSeconds, ["Datasets"] = datasets, ["NotImplementedStrategies"] = JArray.FromObject(notImpl),
                ["Options"] = JObject.FromObject(new { opt.Depths, opt.Turns, opt.CommandsPerTurn, opt.Cycles, opt.Smoke }),
            };
            File.WriteAllText(Path.Combine(runDir, "phase6-report.json"), report.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(runDir, "phase6-report.md"), Markdown(report), new UTF8Encoding(false));
            if (Directory.Exists(scratchRoot)) Directory.Delete(scratchRoot, true);
            exit = failed > 0 ? 1 : (timedOut + notStarted > 0 ? 3 : (notImpl.Count > 0 ? 4 : 0));
            Log($"[Phase6] 결과: 통과 {passed}, 실패 {failed}, 미실행 {notStarted}, 시간초과 {timedOut}, 미구현 전략 [{string.Join(",", notImpl)}], 종료 코드 {exit}");
            Debug.Log(log.ToString());
        }
        catch (Exception ex) { Log("[Phase6] 예상 밖 예외: " + ex); Debug.LogError(log.ToString()); exit = 2; }
        if (Application.isBatchMode) EditorApplication.Exit(exit);
    }

    static bool OverBudget() => budget.Elapsed.TotalSeconds > budgetSeconds;

    // ---------------- 데이터셋·fixture ----------------

    static JObject RunDataset(string inputRoot, DataScale scale, DataComplexity complexity, Options opt)
    {
        var spec = new CanonicalDataSpec { RuntimeScale = scale, Complexity = complexity, MasterProfile = MasterProfile.RuntimeDefaultV1, DataSeed = Seed, Distribution = DistributionProfile.FixedV1 };
        string datasetId = CanonicalDataGenerator.ComputeDatasetId(spec);
        string label = $"{scale}/{complexity}";
        Log($"[Phase6] ===== {label} ({datasetId})");
        var result = new JObject { ["Scale"] = scale.ToString(), ["Complexity"] = complexity.ToString(), ["DatasetId"] = datasetId, ["Rows"] = new JArray() };
        var rows = (JArray)result["Rows"];

        var selectedEngines = Engines(null, new Dictionary<(V2StorageFormat, DataShape), string>(), opt);
        var selectedStores = new HashSet<(V2StorageFormat, DataShape)>(selectedEngines.Where(e => e.Shape != "Canonical")
            .Select(e => (e.IsSqlite ? V2StorageFormat.SQLite : V2StorageFormat.LiteDB, (DataShape)Enum.Parse(typeof(DataShape), e.Shape))));
        var inputStores = new HashSet<(V2StorageFormat, DataShape)>(selectedStores) { (V2StorageFormat.SQLite, DataShape.Relational) };
        var shaBefore = new Dictionary<string, string>(); V2Artifact first = null; string initialHash = null;
        foreach (var (format, shape) in Stores.Where(inputStores.Contains))
        {
            var a = V2DatasetBuilder.VerifyPublished(V2DatasetPath.ArtifactDirectory(inputRoot, format, shape, scale.ToString(), datasetId), format, shape);
            foreach (var f in new[] { a.DbPath, a.ManifestPath }) shaBefore[f] = Sha256(f);
            if (first == null) { first = a; initialHash = a.RestoredHash; }
            Check(a.RestoredHash == initialHash, $"{label} {format}/{shape}: VerifyPublished 통과·해시 일치");
        }
        var canonical = first.Restored;
        result["InitialCanonicalHash"] = initialHash;

        // fixture: 높은 Tick/Turn/RandomState + (C3) 다중 보상. 모든 파일은 별도 scratch에만 쓴다.
        var rt = CFixture.WithHighWorld(canonical.Runtime);
        var master = complexity == DataComplexity.C3_High ? CFixture.MultiRewardMaster(canonical, rt, out _) : null;
        var fixture = new CanonicalDataSet(complexity, master ?? canonical.Master, rt);
        Check(CanonicalStateValidator.Validate(fixture).Count == 0, $"{label}: fixture Canonical 불변 조건");
        string fixtureHash = CanonicalStateHash.Compute(fixture);
        var paths = WriteFixture(fixture, datasetId, fixtureHash, Path.Combine(scratchRoot, "fixture-" + scale + "-" + complexity), selectedStores);
        result["FixtureHash"] = fixtureHash; result["FixtureMultiReward"] = master != null;
        var keys = ColdFixtureKeys.Pick(fixture);
        var engines = Engines(fixture, paths, opt);

        foreach (var e in engines) // 초기 적재 해시 (fixture) 확인
            using (var s = e.Create())
            {
                string h = HashOf(s, out int issues);
                Check(h == fixtureHash && issues == 0, $"{label} {e.Name}: fixture 적재 해시·검증기 (적재 {s.HydrationMs:F1}ms, 준비 {s.PrepareMs:F1}ms)");
                var w = WorldTurn.Read(s);
                Check(w.Tick == CConst.HighTick && w.Turn == CConst.StartTurn && w.Random == CConst.HighRandom, $"{label} {e.Name}: Int64 Tick·Turn·UInt64 RandomState 적재 보존");
            }

        if (opt.Mode != "Measure") VerifyAll(label, fixture, keys, engines, opt, rows, datasetId, initialHash, inputRoot);
        if (opt.Mode != "Verify") rows.Add(new JObject { ["TestId"] = "Measure", ["Status"] = "NotStarted", ["Reason"] = "짧은 측정은 이번 구현 범위에 포함하지 못함" }.Also(() => notStarted++));

        var changed = shaBefore.Where(kv => Sha256(kv.Key) != kv.Value).Select(kv => kv.Key).ToList();
        Check(changed.Count == 0, $"{label}: 읽은 원본 DB·Manifest {shaBefore.Count}개 SHA-256 전후 일치");
        result["SourcesPreserved"] = changed.Count == 0;
        return result;
    }

    static JObject Also(this JObject o, Action a) { a(); return o; }

    static Dictionary<(V2StorageFormat, DataShape), string> WriteFixture(CanonicalDataSet fixture, string datasetId, string hash, string dir,
        ISet<(V2StorageFormat, DataShape)> selected = null)
    {
        Directory.CreateDirectory(dir);
        var builders = new Dictionary<(V2StorageFormat, DataShape), IV2FormatBuilder>
        {
            [(V2StorageFormat.SQLite, DataShape.Relational)] = new SqliteV2FormatBuilder(), [(V2StorageFormat.SQLite, DataShape.Document)] = new SqliteDocumentV2FormatBuilder(), [(V2StorageFormat.SQLite, DataShape.Sparse)] = new SqliteSparseV2FormatBuilder(),
            [(V2StorageFormat.LiteDB, DataShape.Relational)] = new LiteDbRelationalV2FormatBuilder(), [(V2StorageFormat.LiteDB, DataShape.Document)] = new LiteDbV2FormatBuilder(), [(V2StorageFormat.LiteDB, DataShape.Sparse)] = new LiteDbSparseV2FormatBuilder(),
        };
        var paths = new Dictionary<(V2StorageFormat, DataShape), string>();
        foreach (var kv in builders)
        {
            if (selected != null && !selected.Contains(kv.Key)) continue;
            var (format, shape) = kv.Key;
            string path = Path.Combine(dir, $"{format}_{shape}.db");
            var header = new V2ArtifactHeader { DatasetId = datasetId, CanonicalStateHash = hash, SchemaVersion = CanonicalDataSet.SchemaVersion, GeneratorVersion = CanonicalDataGenerator.GeneratorVersion, HashFormatVersion = CanonicalStateHash.FormatVersion, StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion, Complexity = fixture.Complexity.ToString(), Shape = shape.ToString(), Format = V2DatasetPath.FormatName(format) };
            kv.Value.Write(fixture, header, path, System.Threading.CancellationToken.None, null);
            if (CanonicalStateHash.Compute(kv.Value.Read(path).Data) != hash) throw new InvalidOperationException("fixture 재개방 해시 불일치: " + path);
            paths[kv.Key] = path;
        }
        return paths;
    }

    static List<EngineSpec> Engines(CanonicalDataSet canonical, Dictionary<(V2StorageFormat, DataShape), string> paths, Options opt)
    {
        string Db(V2StorageFormat f, DataShape s) => paths[(f, s)];
        var all = new List<EngineSpec>
        {
            new EngineSpec { Engine = "Collection", Shape = "Canonical", Create = () => new CollectionSession(canonical) },
            new EngineSpec { Engine = "OptimizedCollection", Shape = "Canonical", Create = () => new OptimizedCollectionSession(canonical) },
        };
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse }) { var s = shape; all.Add(new EngineSpec { Engine = "SQLiteNative", Shape = s.ToString(), Create = () => new SqliteNativeSession(Db(V2StorageFormat.SQLite, s), s) }); }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse }) { var s = shape; all.Add(new EngineSpec { Engine = "SQLiteORM", Shape = s.ToString(), Create = () => new SqliteOrmSession(Db(V2StorageFormat.SQLite, s), s) }); }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
        {
            var s = shape;
            all.Add(new EngineSpec { Engine = "LiteDB", Shape = s.ToString(), Create = () => s == DataShape.Document ? (HotPathSession)new LiteDbDocumentSession(Db(V2StorageFormat.LiteDB, s)) : new LiteDbFlatSession(Db(V2StorageFormat.LiteDB, s), s) });
        }
        var smoke = new HashSet<string> { "Collection/Canonical", "SQLiteNative/Relational", "LiteDB/Document" };
        return all.Where(e => e.Engine == "Collection" || (opt.Smoke ? smoke.Contains(e.Name) : (opt.Engines.Count == 0 || opt.Engines.Contains(e.Engine) || opt.Engines.Contains(e.Name)))).ToList();
    }

    static string HashOf(HotPathSession s, out int issues)
    {
        var d = s.ExportState(Path.Combine(scratchRoot, "export"));
        issues = CanonicalStateValidator.Validate(d).Count;
        return CanonicalStateHash.Compute(d);
    }

    static bool Wanted(Options o, string id) => o.Cases.Count == 0 || o.Cases.Contains(id) || o.Cases.Contains(id.Replace("C-", ""));
    static bool WantedStrategy(Options o, string name) => o.Strategies.Count == 0 || o.Strategies.Contains(name);

    static JObject Row(string testId, string strategy, EngineSpec e, string status, string problem = null) =>
        new JObject { ["TestId"] = testId, ["Strategy"] = strategy, ["Engine"] = e?.Engine, ["Shape"] = e?.Shape, ["Status"] = status, ["Problem"] = problem };

    /// <summary>검증 하나를 실행해 Passed/Failed/TimedOut 행을 만든다. 예산이 끝났다면 NotStarted로 남긴다.</summary>
    static void Case(JArray rows, string label, string testId, string strategy, EngineSpec e, Func<string> body)
    {
        if (OverBudget()) { rows.Add(Row(testId, strategy, e, "NotStarted", "시간 예산 초과 — 조합 경계에서 중단").Also(() => notStarted++)); Log($"  [SKIP] {label} {testId} {strategy} {e?.Name}: 예산 초과"); return; }
        string problem; var sw = Stopwatch.StartNew();
        try { problem = body(); } catch (Exception ex) { problem = ex.GetType().Name + ": " + ex.Message; }
        Check(problem == null, $"{label} {testId} {strategy} {e?.Name}: {(problem ?? "OK")} ({sw.ElapsedMilliseconds}ms)");
        var row = Row(testId, strategy, e, problem == null ? "Passed" : "Failed", problem); row["ElapsedMs"] = sw.ElapsedMilliseconds;
        rows.Add(row);
    }

    // ---------------- 정합성 ----------------

    static void VerifyAll(string label, CanonicalDataSet fixture, ColdFixtureKeys keys, List<EngineSpec> engines, Options opt, JArray rows, string datasetId, string initialHash, string inputRoot)
    {
        var cx = fixture.Complexity;
        var scenarios = CScenarios.Build(fixture, keys).Where(sc => (int)cx >= (int)sc.MinComplexity && Wanted(opt, sc.Id)).ToList();
        var oracleAfter = new Dictionary<string, string>();
        foreach (var sc in scenarios) oracleAfter[sc.Id] = OracleCommit(fixture, sc.Mutations);

        if (WantedStrategy(opt, "CSharpJournal") || WantedStrategy(opt, "SQLiteSavepoint") || WantedStrategy(opt, "LiteDbTransaction"))
        {
            foreach (var sc in scenarios)
                foreach (var e in engines.Where(e => WantedStrategy(opt, TxName(e))))
                    Case(rows, label, sc.Id, TxName(e), e, () => VerifyUncommitted(e, sc, oracleAfter[sc.Id]));
            if (cx == DataComplexity.C3_High && Wanted(opt, "C-R07"))
                foreach (var e in engines.Where(e => WantedStrategy(opt, TxName(e)))) Case(rows, label, "C-R07", TxName(e), e, () => VerifyQuest(e, fixture, keys));
            if (Wanted(opt, "NestedSavepoint") && WantedStrategy(opt, "SQLiteSavepoint"))
            {
                var nested = CScenarios.Build(fixture, keys).First(sc => sc.Id == "C-R01");
                foreach (var e in engines.Where(x => x.IsSqlite)) Case(rows, label, "NestedSavepoint", "SQLiteSavepoint", e, () => VerifyNestedSavepoint(e, fixture, nested));
                foreach (var e in engines.Where(x => x.Engine == "LiteDB")) rows.Add(Row("NestedSavepoint", "LiteDbTransaction", e, "Unsupported", "LiteDB는 중첩 savepoint 의미를 제공하지 않음"));
            }
        }

        if (opt.Mode == "Measure") return;
        foreach (string name in StrategyCatalog.History.Where(_ => Wanted(opt, "C-R08") || Wanted(opt, "C-R09") || Wanted(opt, "C-R10")))
        {
            if (!WantedStrategy(opt, name)) continue;
            foreach (var e in engines)
            {
                bool supported = name.StartsWith("CSharp", StringComparison.Ordinal) ? e.Shape == "Canonical" :
                    name == "LiteDbHistory" ? e.Engine == "LiteDB" : e.IsSqlite;
                if (!supported) { rows.Add(Row("History", name, e, "Unsupported", "이 엔진/방식 조합은 지원하지 않음")); continue; }
                foreach (int depth in opt.Depths)
                {
                    if (Wanted(opt, "C-R08")) Case(rows, label, $"C-R08/D{depth}", name, e, () => VerifyHistory(name, e, fixture, keys, depth, opt, "R08"));
                    if (depth == opt.Depths.Max())
                    {
                        if (Wanted(opt, "C-R09")) Case(rows, label, $"C-R09/D{depth}", name, e, () => VerifyHistory(name, e, fixture, keys, depth, opt, "R09"));
                        if (Wanted(opt, "C-R10")) Case(rows, label, $"C-R10/D{depth}", name, e, () => VerifyHistory(name, e, fixture, keys, depth, opt, "R10"));
                    }
                }
            }
        }
        if (Wanted(opt, "SaveLoad")) VerifySaveLoad(label, fixture, keys, engines, opt, rows, datasetId, initialHash, inputRoot);
        if (Wanted(opt, "HistorySave"))
            foreach (string name in StrategyCatalog.History.Where(n => WantedStrategy(opt, n)))
                foreach (var e in engines.Where(e => name.StartsWith("CSharp", StringComparison.Ordinal) ? e.Shape == "Canonical" :
                    name == "LiteDbHistory" ? e.Engine == "LiteDB" : e.IsSqlite))
                    Case(rows, label, "HistorySave", name, e, () => VerifyHistorySave(name, e, fixture, keys, opt, datasetId, initialHash, inputRoot));
        if (Wanted(opt, "SaveNativeCorruption"))
            foreach (var e in engines.Where(e => e.Name == "SQLiteNative/Relational"))
                Case(rows, label, "SaveNativeCorruption", "SQLiteNativeBackup", e, () => VerifyNativeCorruption(e, fixture, datasetId, initialHash, inputRoot));
        if (Wanted(opt, "FailureContract"))
            foreach (var e in engines.Where(e => e.Shape == "Canonical" || e.Engine == "LiteDB" || e.IsSqlite))
                Case(rows, label, "FailureContract", e.Shape == "Canonical" ? "CSharpDelta" : e.IsSqlite ? "SQLiteChangeLog" : "LiteDbHistory", e,
                    () => VerifyFailureContract(e, fixture));
        foreach (var n in StrategyCatalog.NotImplemented.Where(n => WantedStrategy(opt, n)))
            rows.Add(new JObject { ["TestId"] = "History", ["Strategy"] = n, ["Status"] = "NotStarted", ["Problem"] = "이번 구현에 포함하지 못함" }.Also(() => notStarted++));
    }

    static string TxName(EngineSpec e) => e.IsSqlite ? "SQLiteSavepoint" : e.Engine == "LiteDB" ? "LiteDbTransaction" : "CSharpJournal";

    static string OracleCommit(CanonicalDataSet fixture, IEnumerable<TraceCommand> cmds)
    {
        using (var o = new CollectionSession(fixture))
        {
            var r = new HotResult(); o.BeginTick();
            foreach (var c in cmds) TraceRunner.Run(o, c, r);
            o.CommitTick();
            return HashOf(o, out _);
        }
    }

    static string VerifyUncommitted(EngineSpec e, UncommittedScenario sc, string expectedAfter)
    {
        using (var s = e.Create())
        {
            var r = new HotResult();
            string h0 = HashOf(s, out int i0); string pre = Probe.Signature(s, sc.Probes);
            if (i0 != 0) return "초기 검증기 이슈";
            // (a) 전체 변경 → 중간 변경 관측 → 롤백
            s.BeginTick(); string point = (s as SqliteSessionBase)?.SavepointBegin();
            foreach (var c in sc.Mutations) TraceRunner.Run(s, c, r);
            string mid = Probe.Signature(s, sc.Probes);
            WorldTurn.Advance(s); // Exercise actual WorldState mutation inside the rollback boundary.
            if (point != null) { ((SqliteSessionBase)s).SavepointRollbackTo(point); ((SqliteSessionBase)s).SavepointRelease(point); }
            s.RollbackTick();
            if (mid == pre) return "변경이 실제로 일어나지 않음(Probe 불변)";
            string h1 = HashOf(s, out int i1);
            if (h1 != h0 || i1 != 0) return $"롤백 뒤 해시 불일치 {Short(h1)} ≠ {Short(h0)} (검증기 {i1})";
            if (Probe.Signature(s, sc.Probes) != pre) return "롤백 뒤 대표 조회 불일치";
            // (b) 마지막 명령 직전 강제 실패 → 롤백
            if (sc.Mutations.Length > 1)
            {
                s.BeginTick(); point = (s as SqliteSessionBase)?.SavepointBegin();
                try { for (int i = 0; i < sc.Mutations.Length - 1; i++) TraceRunner.Run(s, sc.Mutations[i], r); throw new ForcedFailureException("강제"); }
                catch (ForcedFailureException)
                {
                    if (point != null) { ((SqliteSessionBase)s).SavepointRollbackTo(point); ((SqliteSessionBase)s).SavepointRelease(point); }
                    s.RollbackTick();
                }
                if (HashOf(s, out _) != h0) return "중간 실패 롤백 뒤 해시 불일치";
            }
            // (c) 같은 세션에서 성공 턴 → 독립 기준(Collection)과 해시 일치
            s.BeginTick(); point = (s as SqliteSessionBase)?.SavepointBegin();
            foreach (var c in sc.Mutations) TraceRunner.Run(s, c, r);
            if (point != null) ((SqliteSessionBase)s).SavepointRelease(point);
            s.CommitTick();
            string h2 = HashOf(s, out int i2);
            if (h2 != expectedAfter || i2 != 0) return $"롤백 뒤 같은 세션 성공 턴 해시 {Short(h2)} ≠ 기준 {Short(expectedAfter)}";
            return null;
        }
    }

    static string VerifyFailureContract(EngineSpec e, CanonicalDataSet fixture)
    {
        var strategy = StrategyCatalog.Create(e.Shape == "Canonical" ? "CSharpDelta" :
            e.IsSqlite ? "SQLiteChangeLog" : "LiteDbHistory", Path.Combine(scratchRoot, "export"));
        using (var run = new HistoryRunner(strategy, e.Create(), 2))
        {
            run.Initialize();
            var s = run.Session;
            string initial = HashOf(s, out _);
            long next = run.History.NextCheckpointId;
            var id = fixture.Runtime.Entities.First(x => x.CurrentHp > 0).EntityId;
            var damage = TraceCommand.FromHot(HotOp.H02, id, amount: 1);
            var invalid = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C06, EntityId = id, A = 1, B = 0, C = 3 });
            var cmds = new[] { damage, invalid };
            if (run.RunTurn(cmds, TraceRunner.Hash(cmds)).Committed ||
                run.History.NextCheckpointId != next || HashOf(s, out _) != initial || s.InTick)
                return "예상하지 않은 거부/미지원 명령이 턴을 커밋함";
            s.BeginTick();
            try
            {
                var r = new HotResult(); TraceRunner.Run(s, damage, r);
                string mid = Probe.Signature(s, new[] { Probe.Cmd(TraceCommand.FromHot(HotOp.H04, id)) });
                if (run.RunTurn(cmds, TraceRunner.Hash(cmds)).Committed || !s.InTick ||
                    Probe.Signature(s, new[] { Probe.Cmd(TraceCommand.FromHot(HotOp.H04, id)) }) != mid)
                    return "호출자 소유 트랜잭션 변경";
                if (run.Undo() != MoveResult.Rejected || run.Redo() != MoveResult.Rejected)
                    return "열린 틱에서 이력 이동 허용";
            }
            finally { s.RollbackTick(); }
            if (HashOf(s, out _) != initial) return "실패 계약 롤백 해시 불일치";
            var one = new[] { damage };
            if (!run.RunTurn(one, TraceRunner.Hash(one)).Committed || run.Undo() != MoveResult.Ok ||
                HashOf(run.Session, out _) != initial) return "실패 뒤 정상 실행/복구 불일치";
            return null;
        }
    }

    static string VerifyNestedSavepoint(EngineSpec e, CanonicalDataSet fixture, UncommittedScenario sc)
    {
        if (sc.Mutations.Length < 2) return "중첩 시나리오는 명령 2개 이상 필요";
        using (var s = (SqliteSessionBase)e.Create())
        {
            var r = new HotResult(); string h0 = HashOf(s, out _);
            try { s.SavepointBegin(); return "열린 틱 밖에서 Savepoint가 만들어짐"; } catch (InvalidOperationException) { }
            s.BeginTick();
            string p0 = Probe.Signature(s, sc.Probes);
            string sp1 = s.SavepointBegin(); TraceRunner.Run(s, sc.Mutations[0], r); string p1 = Probe.Signature(s, sc.Probes);
            string sp2 = s.SavepointBegin(); TraceRunner.Run(s, sc.Mutations[1], r); string p2 = Probe.Signature(s, sc.Probes);
            if (p0 == p1 || p1 == p2) return "P1/P2 이전·수정 상태가 구분되지 않음";
            s.SavepointRollbackTo(sp2); s.SavepointRelease(sp2);
            if (Probe.Signature(s, sc.Probes) != p1) return "P2 복구 뒤 P1 상태와 다름";
            try { s.SavepointRollbackTo("x; DROP TABLE v2_world_state"); return "임의 SQL Savepoint 이름이 허용됨"; } catch (ArgumentException) { }
            s.SavepointRollbackTo(sp1); s.SavepointRelease(sp1);
            if (Probe.Signature(s, sc.Probes) != p0) return "P1 복구 뒤 초기 상태와 다름";
            s.RollbackTick();
            if (HashOf(s, out _) != h0) return "외부 롤백 뒤 해시 불일치";
            // 살아남은 prefix를 정상 커밋
            s.BeginTick(); sp1 = s.SavepointBegin(); TraceRunner.Run(s, sc.Mutations[0], r); sp2 = s.SavepointBegin(); TraceRunner.Run(s, sc.Mutations[1], r);
            s.SavepointRollbackTo(sp2); s.SavepointRelease(sp2); s.SavepointRelease(sp1); s.CommitTick();
            string expected = OracleCommit(fixture, sc.Mutations.Take(1));
            string h1 = HashOf(s, out int issues);
            if (h1 != expected || issues != 0) return $"prefix 커밋 해시 {Short(h1)} ≠ 기준 {Short(expected)}";
            try { s.SavepointRollbackTo("sp_c6_1"); return "커밋 뒤 Savepoint 복구가 허용됨"; } catch (Exception) { }
            if (HashOf(s, out _) != h1) return "커밋 뒤 실패한 복구가 상태를 바꿈";
            return null;
        }
    }

    static string VerifyQuest(EngineSpec e, CanonicalDataSet fixture, ColdFixtureKeys k)
    {
        if (k.QuestId == 0) return "InProgress 퀘스트 없음";
        var rewards = fixture.Master.QuestRewards.Where(q => q.QuestId == k.QuestId).ToArray();
        if (rewards.Length < 2) return "다중 보상 fixture 누락";
        var cmd = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C08, EntityId = k.QuestEntity, A = k.QuestId, B = k.QuestRequired });
        var fail = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C08, EntityId = k.QuestEntity, A = k.QuestId, B = k.QuestRequired, FailAfter = 1 });
        var probes = new[] { Probe.Cmd(TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C01, EntityId = k.QuestEntity, A = 1 })), Probe.Cmd(TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C10 })) };
        string expected = OracleCommit(fixture, new[] { cmd });
        using (var s = e.Create())
        {
            var r = new HotResult(); string h0 = HashOf(s, out _); string pre = Probe.Signature(s, probes);
            s.BeginTick(); string point = (s as SqliteSessionBase)?.SavepointBegin(); TraceRunner.Run(s, cmd, r);
            if (r.Status != ColdCode.Ok || r.V2 != rewards.Length) return $"보상 지급 결과 {r.Status}/{r.V2}";
            if (Probe.Signature(s, probes) == pre) return "보상이 지급되지 않음";
            if (point != null) { ((SqliteSessionBase)s).SavepointRollbackTo(point); ((SqliteSessionBase)s).SavepointRelease(point); }
            s.RollbackTick();
            if (HashOf(s, out _) != h0) return "보상 롤백 해시 불일치";
            s.BeginTick(); point = (s as SqliteSessionBase)?.SavepointBegin();
            try { TraceRunner.Run(s, fail, r); return "FailAfter=1이 예외를 내지 않음"; }
            catch (ForcedFailureException)
            {
                if (point != null) { ((SqliteSessionBase)s).SavepointRollbackTo(point); ((SqliteSessionBase)s).SavepointRelease(point); }
                s.RollbackTick();
            }
            if (HashOf(s, out _) != h0) return "강제 실패 롤백 해시 불일치";
            s.BeginTick(); point = (s as SqliteSessionBase)?.SavepointBegin(); TraceRunner.Run(s, cmd, r);
            if (point != null) ((SqliteSessionBase)s).SavepointRelease(point);
            s.CommitTick();
            string h1 = HashOf(s, out int issues);
            if (h1 != expected || issues != 0) return $"재시도 성공 해시 {Short(h1)} ≠ 기준 {Short(expected)}";
            s.BeginTick(); TraceRunner.Run(s, cmd, r);
            if (r.Status != ColdCode.AlreadyRewarded) { s.RollbackTick(); return "중복 지급이 차단되지 않음"; }
            s.RollbackTick();
            return null;
        }
    }

    // ---------------- 이력 (C-R08~10) ----------------

    sealed class Oracle
    {
        public List<string> Hash = new List<string>(); public List<WorldTurn.WorldInfo> World = new List<WorldTurn.WorldInfo>();
        public List<ulong> Prng = new List<ulong>(); public List<List<int[]>> Results = new List<List<int[]>>();
    }

    /// <summary>Collection 세션에서 같은 턴을 순서대로 실행해 체크포인트별 기준 해시·World·난수·결과를 만든다.</summary>
    static Oracle RunOracle(CanonicalDataSet fixture, IReadOnlyList<CTurn> turns)
    {
        var o = new Oracle();
        using (var s = new CollectionSession(fixture))
        {
            o.Hash.Add(HashOf(s, out _)); o.World.Add(WorldTurn.Read(s));
            var r = new HotResult();
            foreach (var t in turns)
            {
                var res = new List<int[]>();
                s.BeginTick();
                foreach (var c in t.Commands) { TraceRunner.Run(s, c, r); var l = new List<int>(); r.AppendTo(l); res.Add(l.ToArray()); }
                o.Prng.Add(WorldTurn.Advance(s)); s.CommitTick();
                o.Hash.Add(HashOf(s, out int issues)); o.World.Add(WorldTurn.Read(s)); o.Results.Add(res);
                if (issues != 0) throw new InvalidOperationException("기준 Collection 검증기 이슈");
            }
        }
        return o;
    }

    static bool SameWorld(WorldTurn.WorldInfo a, WorldTurn.WorldInfo b) => a.Tick == b.Tick && a.Turn == b.Turn && a.Random == b.Random && a.NextEntity == b.NextEntity && a.NextInventory == b.NextInventory && a.NextStatus == b.NextStatus;

    static string CheckAt(HistoryRunner run, Oracle o, int index, string what)
    {
        string h = HashOf(run.Session, out int issues);
        if (h != o.Hash[index] || issues != 0) return $"{what}: 해시 {Short(h)} ≠ 기준[{index}] {Short(o.Hash[index])} (검증기 {issues})";
        var w = WorldTurn.Read(run.Session);
        if (!SameWorld(w, o.World[index])) return $"{what}: Tick/Turn/RandomState/ID counter 불일치";
        run.History.Current.StateHash = h;
        return null;
    }

    static string VerifyHistory(string strategyName, EngineSpec e, CanonicalDataSet fixture, ColdFixtureKeys keys, int depth, Options opt, string kind)
    {
        int n = kind == "R08" ? (depth == 1 ? 3 : opt.Turns) : Math.Min(opt.Turns, depth + 2);
        var turns = CScenarios.HistoryTurns(fixture, keys, n, opt.CommandsPerTurn, 3);
        var oracle = RunOracle(fixture, turns);
        var strategy = StrategyCatalog.Create(strategyName, Path.Combine(scratchRoot, "export"));
        using (var run = new HistoryRunner(strategy, e.Create(), depth))
        {
            run.Initialize();
            string p = CheckAt(run, oracle, 0, "초기"); if (p != null) return p;
            for (int t = 0; t < n; t++)
            {
                var results = new List<int[]>();
                var o = run.RunTurn(turns[t].Commands, turns[t].Hash, results, expectedStatuses: oracle.Results[t].Select(r => r[0]).ToArray());
                if (!o.Committed) return $"턴 {t} 실패: {o.Error}";
                if (o.Prng != oracle.Prng[t]) return $"턴 {t} 난수 출력 불일치";
                for (int i = 0; i < results.Count; i++) if (!results[i].SequenceEqual(oracle.Results[t][i])) return $"턴 {t} 명령 {i} 결과가 기준과 다름";
                p = CheckAt(run, oracle, t + 1, $"턴 {t + 1} 커밋"); if (p != null) return p;
            }
            int maxBack = Math.Min(n, depth);
            if (run.History.Count != maxBack + 1) return $"이력 상태 수 {run.History.Count} ≠ {maxBack + 1}";
            if (n > depth && run.Restore(1) != MoveResult.NotAvailable) return "깊이 초과로 제거된 Checkpoint가 복구됨";

            if (kind == "R08")
            {
                long latestId = run.History.Current.Id;
                for (int k = 1; k <= maxBack; k++)
                {
                    if (run.Undo() != MoveResult.Ok) return $"Undo {k} 실패";
                    p = CheckAt(run, oracle, n - k, $"Undo {k}"); if (p != null) return p;
                }
                if (run.Undo() != MoveResult.NotAvailable) return "최초 상태에서 Undo가 허용됨";
                p = CheckAt(run, oracle, n - maxBack, "경계 Undo 뒤"); if (p != null) return p;
                if (run.Restore(latestId) != MoveResult.Ok) return "최신 Checkpoint 복구 실패";
                p = CheckAt(run, oracle, n, "N턴 복구"); if (p != null) return p;
                if (run.Redo() != MoveResult.NotAvailable) return "최신 상태에서 Redo가 허용됨";
                if (run.Restore(long.MaxValue) != MoveResult.NotAvailable || run.Restore(-5) != MoveResult.NotAvailable) return "잘못된 CheckpointId가 허용됨";
                return null;
            }
            if (kind == "R09")
            {
                for (int c = 0; c < opt.Cycles; c++)
                {
                    int m = Math.Min(maxBack, 1 + c % 3);
                    for (int k = 1; k <= m; k++) { if (run.Undo() != MoveResult.Ok) return "Undo 실패"; p = CheckAt(run, oracle, n - k, $"사이클 {c} Undo {k}"); if (p != null) return p; }
                    for (int k = m - 1; k >= 0; k--) { if (run.Redo() != MoveResult.Ok) return "Redo 실패"; p = CheckAt(run, oracle, n - k, $"사이클 {c} Redo"); if (p != null) return p; }
                }
                if (run.Redo() != MoveResult.NotAvailable) return "최신 Redo가 무변경이 아님";
                return null;
            }
            // R10: 과거 → 실패 분기(Redo 유지) → 성공 분기(Redo 제거)
            int back = Math.Min(2, maxBack);
            for (int k = 0; k < back; k++) if (run.Undo() != MoveResult.Ok) return "분기 전 Undo 실패";
            int cursorIndex = n - back;
            long nextId = run.History.NextCheckpointId; var redoIds = Enumerable.Range(run.History.Cursor + 1, run.History.Count - run.History.Cursor - 1).Select(i => run.History[i].Id).ToList();
            var branch = CScenarios.HistoryTurns(fixture, keys, n + 1, opt.CommandsPerTurn, 9)[0]; // 다른 stream의 Mixed 턴
            var expectedBranch = RunOracle(fixture, turns.Take(cursorIndex).Concat(new[] { branch }).ToList());
            var statuses = expectedBranch.Results[cursorIndex].Select(r => r[0]).ToArray();
            var failed = run.RunTurn(branch.Commands, branch.Hash, null, forceFailAfter: Math.Min(2, branch.Commands.Length), expectedStatuses: statuses);
            if (failed.Committed) return "실패 분기가 커밋됨";
            if (!run.History.CanRedo || run.History.NextCheckpointId != nextId) return "실패 분기가 Redo/ID를 소모함";
            p = CheckAt(run, oracle, cursorIndex, "실패 분기 뒤"); if (p != null) return p;
            var okTurn = run.RunTurn(branch.Commands, branch.Hash, expectedStatuses: statuses);
            if (!okTurn.Committed) return "정상 분기 실패: " + okTurn.Error;
            if (okTurn.CheckpointId != nextId || okTurn.Dropped != redoIds.Count) return $"분기 ID/Redo 제거 불일치 (ID {okTurn.CheckpointId}/{nextId}, 제거 {okTurn.Dropped}/{redoIds.Count})";
            if (run.History.CanRedo) return "분기 뒤에도 Redo가 남음";
            foreach (long id in redoIds) if (run.Restore(id) != MoveResult.NotAvailable) return "폐기된 Checkpoint가 복구됨";
            p = CheckAt(run, expectedBranch, cursorIndex + 1, "분기 최종"); if (p != null) return p;
            if (run.Undo() != MoveResult.Ok) return "분기 뒤 Undo 실패";
            p = CheckAt(run, expectedBranch, cursorIndex, "분기 Undo"); if (p != null) return p;
            if (run.Redo() != MoveResult.Ok) return "분기 뒤 Redo 실패";
            return CheckAt(run, expectedBranch, cursorIndex + 1, "분기 Redo");
        }
    }


    // ---------------- C-SaveLoad ----------------

    static HotPathSession Reopen(EngineSpec original, CanonicalDataSet state, string datasetId, string dir, Options opt)
    {
        if (original.Engine == "Collection") return new CollectionSession(state);
        if (original.Engine == "OptimizedCollection") return new OptimizedCollectionSession(state);
        var selected = new HashSet<(V2StorageFormat, DataShape)> { (original.IsSqlite ? V2StorageFormat.SQLite : V2StorageFormat.LiteDB,
            (DataShape)Enum.Parse(typeof(DataShape), original.Shape)) };
        var paths = WriteFixture(state, datasetId, CanonicalStateHash.Compute(state), dir, selected);
        var e = Engines(state, paths, new Options { Mode = opt.Mode, Engines = new HashSet<string>(), Cases = opt.Cases, Strategies = opt.Strategies, Depths = opt.Depths, Smoke = false }).First(x => x.Name == original.Name);
        return e.Create();
    }

    static void RunTurnPlain(HotPathSession s, CTurn t, HotResult r, out ulong prng)
    {
        s.BeginTick();
        try { foreach (var c in t.Commands) TraceRunner.Run(s, c, r); prng = WorldTurn.Advance(s); s.CommitTick(); }
        catch { s.RollbackTick(); throw; }
    }

    static string Mutated(string src, string dst, Action<string> mutate)
    {
        if (Directory.Exists(dst)) Directory.Delete(dst, true);
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        mutate(dst);
        return dst;
    }

    static void VerifySaveLoad(string label, CanonicalDataSet fixture, ColdFixtureKeys keys, List<EngineSpec> engines, Options opt, JArray rows, string datasetId, string initialHash, string inputRoot)
    {
        string saveRoot = Path.Combine(scratchRoot, "saves-" + fixture.Complexity);
        Directory.CreateDirectory(saveRoot);
        var turns = CScenarios.HistoryTurns(fixture, keys, 3, opt.CommandsPerTurn, 5);
        var oracle = RunOracle(fixture, turns);
        var probes = new[] { Probe.Cmd(TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C10 })), Probe.Cmd(TraceCommand.FromHot(HotOp.H04, 0, 0, 0)).Also2(p => { }) };
        foreach (var e in engines)
        {
            Case(rows, label, "SaveLoad/Portable", "StateOnly", e, () =>
            {
                CanonicalDataSet saved; string savedHash; string sig; var r = new HotResult();
                string dir;
                using (var s = e.Create())
                {
                    RunTurnPlain(s, turns[0], r, out _); RunTurnPlain(s, turns[1], r, out ulong p2);
                    if (p2 != oracle.Prng[1]) return "난수 출력 불일치";
                    s.BeginTick();
                    try { GameSave.Save(saveRoot, new GameSave.SaveInput { SourceRoot = inputRoot, SaveId = "open-" + Guid.NewGuid().ToString("N"), SourceDatasetId = datasetId, InitialHash = initialHash, Engine = e.Engine, Shape = e.Shape, State = fixture, InTick = s.InTick }, fixture.Master); s.RollbackTick(); return "열린 트랜잭션 저장이 허용됨"; }
                    catch (SaveException) { s.RollbackTick(); }
                    saved = s.ExportState(Path.Combine(scratchRoot, "export")); savedHash = CanonicalStateHash.Compute(saved);
                    if (savedHash != oracle.Hash[2]) return "저장 전 상태가 기준과 다름";
                    sig = Probe.Signature(s, new[] { probes[0] });
                    dir = GameSave.Save(saveRoot, new GameSave.SaveInput { SourceRoot = inputRoot, SaveId = "p-" + e.Engine + e.Shape.Replace("/", "") + Guid.NewGuid().ToString("N").Substring(0, 6), SourceDatasetId = datasetId, InitialHash = initialHash, Engine = e.Engine, Shape = e.Shape, State = saved }, fixture.Master);
                }
                var load = GameSave.Load(dir, datasetId, fixture.Complexity, fixture.Master, initialHash, e.Engine, e.Shape);
                if (load.StateHash != savedHash) return "불러온 해시 불일치";
                using (var s2 = Reopen(e, load.State, datasetId, Path.Combine(scratchRoot, "reopen-" + Guid.NewGuid().ToString("N").Substring(0, 6)), opt))
                {
                    string actual = HashOf(s2, out int issues);
                    if (actual != savedHash || issues != 0) return "새 세션 해시/검증기 불일치";
                    Log($"    {label} {e.Name} Portable 저장/재개방: {savedHash} / {actual}");
                    var w = WorldTurn.Read(s2); if (!SameWorld(w, oracle.World[2])) return "새 세션 World/ID/난수 불일치";
                    if (Probe.Signature(s2, new[] { probes[0] }) != sig) return "새 세션 대표 조회 불일치";
                    RunTurnPlain(s2, turns[2], r, out ulong p3);
                    if (p3 != oracle.Prng[2] || HashOf(s2, out _) != oracle.Hash[3]) return "복구 뒤 다음 턴이 기준과 다름";
                }
                return null;
            });

            if (e.IsSqlite)
                Case(rows, label, "SaveLoad/NativeSqlite", "StateOnly", e, () =>
                {
                    var r = new HotResult(); string dir; string savedHash;
                    using (var s = (SqliteSessionBase)e.Create())
                    {
                        RunTurnPlain(s, turns[0], r, out _); RunTurnPlain(s, turns[1], r, out _);
                        var saved = s.ExportState(Path.Combine(scratchRoot, "export")); savedHash = CanonicalStateHash.Compute(saved);
                        var sw = Stopwatch.StartNew();
                        dir = GameSave.Save(saveRoot, new GameSave.SaveInput { SourceRoot = inputRoot, SaveId = "n-" + e.Name.Replace("/", "") + Guid.NewGuid().ToString("N").Substring(0, 6), SourceDatasetId = datasetId, InitialHash = initialHash, Engine = e.Engine, Shape = e.Shape, State = saved, HistoryStrategy = "SQLiteNativeBackup", NativeWriter = s.BackupToFile }, fixture.Master);
                        Log($"    native 저장 {sw.ElapsedMilliseconds}ms, native.db {new FileInfo(Path.Combine(dir, "native.db")).Length} bytes, state.json {new FileInfo(Path.Combine(dir, "state.json")).Length} bytes");
                    }
                    var load = GameSave.Load(dir, datasetId, fixture.Complexity, fixture.Master, initialHash, e.Engine, e.Shape, expectedStrategy: "SQLiteNativeBackup");
                    if (load.NativeDbPath == null) return "native.db 미등록";
                    var shape = (DataShape)Enum.Parse(typeof(DataShape), e.Shape);
                    using (HotPathSession s2 = e.Engine == "SQLiteNative" ? (HotPathSession)new SqliteNativeSession(load.NativeDbPath, shape) : new SqliteOrmSession(load.NativeDbPath, shape))
                    {
                        string actual = HashOf(s2, out int issues);
                        if (actual != savedHash || issues != 0) return "native 재개방 해시 불일치";
                        Log($"    {label} {e.Name} Native 저장/재개방: {savedHash} / {actual}");
                        RunTurnPlain(s2, turns[2], r, out ulong p3);
                        if (p3 != oracle.Prng[2] || HashOf(s2, out _) != oracle.Hash[3]) return "native 복구 뒤 다음 턴 불일치";
                    }
                    return null;
                });
        }

        // 손상·불일치 거부 (Collection 한 번)
        var col = engines.First(x => x.Engine == "Collection");
        Case(rows, label, "SaveLoad/Corruption", "StateOnly", col, () =>
        {
            string good; using (var s = col.Create()) good = GameSave.Save(saveRoot, new GameSave.SaveInput { SourceRoot = inputRoot, SaveId = "c-" + Guid.NewGuid().ToString("N").Substring(0, 8), SourceDatasetId = datasetId, InitialHash = initialHash, Engine = col.Engine, Shape = col.Shape, State = s.ExportState(Path.Combine(scratchRoot, "export")) }, fixture.Master);
            var cases = new List<(string Name, Action<string> Mutate, string Dataset)>
            {
                ("절단", d => { var f = Path.Combine(d, "state.json"); var b = File.ReadAllBytes(f); File.WriteAllBytes(f, b.Take(b.Length / 2).ToArray()); }, datasetId),
                ("바이트 변조", d => { var f = Path.Combine(d, "state.json"); var b = File.ReadAllBytes(f); b[b.Length / 2] ^= 0x01; File.WriteAllBytes(f, b); }, datasetId),
                ("파일 삭제", d => File.Delete(Path.Combine(d, "state.json")), datasetId),
                ("Manifest 해시 변조", d => { var f = Path.Combine(d, "manifest.json"); File.WriteAllText(f, File.ReadAllText(f).Replace(CanonicalStateHash.Compute(fixture), new string('0', 64))); }, datasetId),
                ("알 수 없는 버전", d => { var f = Path.Combine(d, "manifest.json"); File.WriteAllText(f, File.ReadAllText(f).Replace("\"SaveFormatVersion\":1", "\"SaveFormatVersion\":99")); }, datasetId),
                ("등록 외 파일", d => File.WriteAllText(Path.Combine(d, "extra.bin"), "x"), datasetId),
                ("다른 DatasetId", d => { }, "v2-other"),
                ("초기 해시 불일치", d => EditManifest(d, m => m["InitialCanonicalHash"] = new string('0', 64)), datasetId),
                ("Shape 불일치", d => EditManifest(d, m => m["Shape"] = "Sparse"), datasetId),
                ("Engine 불일치", d => EditManifest(d, m => m["Engine"] = "LiteDB"), datasetId),
                ("Seed 불일치", d => EditManifest(d, m => m["Seed"] = 43), datasetId),
                ("모델별 건수 불일치", d => EditManifest(d, m => m["RuntimeCounts"]["Skills"] = -1), datasetId),
                ("중복 파일 등록", d => EditManifest(d, m => ((JArray)m["Files"]).Add(m["Files"][0].DeepClone())), datasetId),
                ("중복 JSON 필드", d => { string f = Path.Combine(d, "manifest.json"); string json = File.ReadAllText(f); File.WriteAllText(f, "{\"SaveFormatVersion\":1," + json.Substring(1)); }, datasetId),
            };
            foreach (var c in cases)
            {
                string bad = Mutated(good, good + "-bad", c.Mutate);
                try { GameSave.Load(bad, c.Dataset, fixture.Complexity, fixture.Master, initialHash, col.Engine, col.Shape); return $"{c.Name}: 불러오기가 거부되지 않음"; } catch (SaveException) { }
            }
            GameSave.Load(good, datasetId, fixture.Complexity, fixture.Master, initialHash, col.Engine, col.Shape);
            try { GameSave.ValidateOutputRoot(inputRoot, inputRoot); return "원본 발행 경로 쓰기 허용"; } catch (SaveException) { }
            try { GameSave.ValidateOutputRoot(Path.Combine(inputRoot, "V2", "save"), inputRoot); return "원본 하위 경로 쓰기 허용"; } catch (SaveException) { }
            return null;
        });

        // WithHistory: DeepCopy, 중간 Cursor 저장 → 새 세션 Undo/Redo/분기
        var dc = engines.FirstOrDefault(x => x.Engine == "Collection");
        if (dc != null && WantedStrategy(opt, "CSharpDeepCopy"))
            Case(rows, label, "SaveLoad/WithHistory", "CSharpDeepCopy", dc, () =>
            {
                var hturns = CScenarios.HistoryTurns(fixture, keys, 4, opt.CommandsPerTurn, 6);
                var ho = RunOracle(fixture, hturns);
                var strategy = new DeepCopyStrategy(Path.Combine(scratchRoot, "export"));
                string dir;
                using (var run = new HistoryRunner(strategy, dc.Create(), 3))
                {
                    run.Initialize();
                    for (int i = 0; i < hturns.Count; i++)
                        if (!run.RunTurn(hturns[i].Commands, hturns[i].Hash, expectedStatuses: ho.Results[i].Select(r => r[0]).ToArray()).Committed) return "턴 실패";
                    if (run.Undo() != MoveResult.Ok) return "Undo 실패"; // Cursor = 중간(3턴 상태)
                    dir = GameSave.Save(saveRoot, new GameSave.SaveInput { SourceRoot = inputRoot, SaveId = "h-" + Guid.NewGuid().ToString("N").Substring(0, 8), SourceDatasetId = datasetId, InitialHash = initialHash, Engine = "Collection", Shape = "Canonical", State = run.Session.ExportState(Path.Combine(scratchRoot, "export")),
                        HistoryStrategy = "CSharpDeepCopy", Mode = "WithHistory", History = run.History,
                        StateOf = cp => run.ExportCheckpoint(cp, Path.Combine(scratchRoot, "export")) }, fixture.Master);
                }
                var load = GameSave.Load(dir, datasetId, fixture.Complexity, fixture.Master, initialHash, "Collection", "Canonical", expectedStrategy: "CSharpDeepCopy");
                string bad = Mutated(dir, dir + "-history-bad", d =>
                {
                    string file = Path.Combine(d, "history.json");
                    var historyJson = JObject.Parse(File.ReadAllText(file));
                    historyJson["Checkpoints"][0]["Turn"] = -1;
                    File.WriteAllText(file, historyJson.ToString(Formatting.None));
                    EditManifest(d, m =>
                    {
                        var entry = ((JArray)m["Files"]).First(x => (string)x["Name"] == "history.json");
                        entry["Size"] = new FileInfo(file).Length;
                        entry["Sha256"] = GameSave.Sha256File(file);
                    });
                });
                try { GameSave.Load(bad, datasetId, fixture.Complexity, fixture.Master, initialHash, "Collection", "Canonical", expectedStrategy: "CSharpDeepCopy"); return "체크포인트 World 메타데이터 변조 허용"; }
                catch (SaveException) { }
                using (var run = GameSave.RestoreHistory(load, new DeepCopyStrategy(Path.Combine(scratchRoot, "export")),
                    state => new CollectionSession(state), Path.Combine(scratchRoot, "export")))
                {
                    string h = HashOf(run.Session, out _);
                    if (h != ho.Hash[3]) return "Cursor 상태 해시가 기준[3]과 다름";
                    if (run.Redo() != MoveResult.Ok || HashOf(run.Session, out _) != ho.Hash[4]) return "불러온 이력의 Redo 불일치";
                    if (run.Undo() != MoveResult.Ok || run.Undo() != MoveResult.Ok || HashOf(run.Session, out _) != ho.Hash[2]) return "불러온 이력의 Undo 불일치";
                    var branch = CScenarios.HistoryTurns(fixture, keys, 5, opt.CommandsPerTurn, 11)[0];
                    var branchOracle = RunOracle(fixture, hturns.Take(2).Concat(new[] { branch }).ToList());
                    var o = run.RunTurn(branch.Commands, branch.Hash, expectedStatuses: branchOracle.Results[2].Select(r => r[0]).ToArray());
                    if (!o.Committed || o.Dropped != 2 || o.CheckpointId != load.NextCheckpointId) return "불러온 이력에서 분기 실패";
                    if (HashOf(run.Session, out _) != branchOracle.Hash[3]) return "불러온 이력의 분기 해시 불일치";
                    Log($"    {label} WithHistory 재개방: {load.StateHash}, 분기: {branchOracle.Hash[3]}");
                }
                return null;
            });
    }

    static string VerifyHistorySave(string name, EngineSpec engine, CanonicalDataSet fixture, ColdFixtureKeys keys,
        Options opt, string datasetId, string initialHash, string inputRoot)
    {
        string scratch = Path.Combine(scratchRoot, "export");
        string saveRoot = Path.Combine(scratchRoot, "history-saves");
        var turns = CScenarios.HistoryTurns(fixture, keys, 3, opt.CommandsPerTurn, 5);
        var oracle = RunOracle(fixture, turns);
        string directory;
        using (var run = new HistoryRunner(StrategyCatalog.Create(name, scratch), engine.Create(), 2))
        {
            run.Initialize();
            for (int i = 0; i < turns.Count; i++)
                if (!run.RunTurn(turns[i].Commands, turns[i].Hash, expectedStatuses: oracle.Results[i].Select(r => r[0]).ToArray()).Committed)
                    return "이력 저장 준비 턴 실패";
            if (run.Undo() != MoveResult.Ok) return "이력 저장 준비 Undo 실패";
            directory = GameSave.Save(saveRoot, new GameSave.SaveInput
            {
                SourceRoot = inputRoot, SaveId = Guid.NewGuid().ToString("N"), SourceDatasetId = datasetId,
                InitialHash = initialHash, Engine = engine.Engine, Shape = engine.Shape, HistoryStrategy = name,
                Mode = "WithHistory", State = run.Session.ExportState(scratch), History = run.History,
                StateOf = cp => run.ExportCheckpoint(cp, scratch)
            }, fixture.Master);
            if (HashOf(run.Session, out _) != oracle.Hash[2]) return "저장으로 원래 커서가 변경됨";
        }
        var loaded = GameSave.Load(directory, datasetId, fixture.Complexity, fixture.Master, initialHash, engine.Engine, engine.Shape, expectedStrategy: name);
        using (var run = GameSave.RestoreHistory(loaded, StrategyCatalog.Create(name, scratch),
            state => Reopen(engine, state, datasetId, Path.Combine(scratchRoot, "history-reopen-" + Guid.NewGuid().ToString("N")), opt), scratch))
        {
            if (HashOf(run.Session, out _) != oracle.Hash[2] || run.Redo() != MoveResult.Ok ||
                HashOf(run.Session, out _) != oracle.Hash[3] || run.Undo() != MoveResult.Ok || run.Undo() != MoveResult.Ok ||
                HashOf(run.Session, out _) != oracle.Hash[1]) return "저장 이력 Undo/Redo 해시 불일치";
            var branch = CScenarios.HistoryTurns(fixture, keys, 1, opt.CommandsPerTurn, 19)[0];
            var expected = RunOracle(fixture, turns.Take(1).Concat(new[] { branch }).ToList());
            var o = run.RunTurn(branch.Commands, branch.Hash, expectedStatuses: expected.Results[1].Select(x => x[0]).ToArray());
            if (!o.Committed || o.Dropped != 2 || o.CheckpointId != loaded.NextCheckpointId ||
                HashOf(run.Session, out _) != expected.Hash[2]) return "저장 이력 분기 해시 불일치";
            Log($"    {name} {engine.Name} 저장 커서 {loaded.StateHash}, 분기 {expected.Hash[2]}");
        }
        return null;
    }

    static string VerifyNativeCorruption(EngineSpec engine, CanonicalDataSet fixture, string datasetId, string initialHash, string inputRoot)
    {
        string directory;
        using (var session = (SqliteSessionBase)engine.Create())
            directory = GameSave.Save(Path.Combine(scratchRoot, "native-corruption"), new GameSave.SaveInput
            {
                SourceRoot = inputRoot, SaveId = Guid.NewGuid().ToString("N"), SourceDatasetId = datasetId, InitialHash = initialHash,
                Engine = engine.Engine, Shape = engine.Shape, State = session.ExportState(Path.Combine(scratchRoot, "export")),
                HistoryStrategy = "SQLiteNativeBackup", NativeWriter = session.BackupToFile
            }, fixture.Master);
        string bad = Mutated(directory, directory + "-bad", d =>
        {
            string file = Path.Combine(d, "native.db");
            using (var db = new SQLite.SQLiteConnection(file, SQLite.SQLiteOpenFlags.ReadWrite))
                db.Execute("UPDATE v2_world_state SET current_tick=current_tick+1 WHERE id=1");
            EditManifest(d, m =>
            {
                var entry = ((JArray)m["Files"]).First(x => (string)x["Name"] == "native.db");
                entry["Size"] = new FileInfo(file).Length;
                entry["Sha256"] = GameSave.Sha256File(file);
            });
        });
        try
        {
            GameSave.Load(bad, datasetId, fixture.Complexity, fixture.Master, initialHash, engine.Engine, engine.Shape, expectedStrategy: "SQLiteNativeBackup");
            return "파일 해시를 다시 계산한 native 상태 변조가 허용됨";
        }
        catch (SaveException e)
        {
            return e.Message.Contains("native.db 실제 재개방 해시 불일치") ? null : "다른 이유로 거부됨: " + e.Message;
        }
    }

    static void EditManifest(string directory, Action<JObject> edit)
    {
        string path = Path.Combine(directory, "manifest.json");
        var manifest = JObject.Parse(File.ReadAllText(path));
        edit(manifest);
        File.WriteAllText(path, manifest.ToString(Formatting.None));
    }

    static Probe Also2(this Probe p, Action<Probe> a) { a(p); return p; }

    // ---------------- 보고 ----------------

    static string Markdown(JObject report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Phase 6 연구 C 검증 보고 — {report["RunId"]}\n");
        sb.AppendLine($"모드 {report["Mode"]}, 통과 {report["Passed"]}, 실패 {report["Failed"]}, 미실행 {report["NotStarted"]}, 시간초과 {report["TimedOut"]}, 경과 {report["ElapsedSeconds"]:F1}s. 미구현 전략: {report["NotImplementedStrategies"]}\n");
        foreach (JObject d in report["Datasets"])
        {
            sb.AppendLine($"## {d["Scale"]}/{d["Complexity"]} — `{d["DatasetId"]}`\n\nfixture 해시 `{d["FixtureHash"]}`, 다중 보상 {d["FixtureMultiReward"]}, 원본 보존 {d["SourcesPreserved"]}\n");
            sb.AppendLine("| 테스트 | 전략 | 엔진/Shape | 상태 | 비고 |\n| --- | --- | --- | --- | --- |");
            foreach (JObject r in d["Rows"]) sb.AppendLine($"| {r["TestId"]} | {r["Strategy"]} | {r["Engine"]}/{r["Shape"]} | {r["Status"]} | {r["Problem"]} |");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    // ---------------- 공통 ----------------

    static void Check(bool condition, string message) { if (condition) passed++; else failed++; Log((condition ? "  [PASS] " : "  [FAIL] ") + message); }

    static void Log(string line)
    {
        log.AppendLine(line);
        if (logPath != null) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    static string Short(string h) => h == null ? "null" : h.Substring(0, Math.Min(12, h.Length));

    static Dictionary<string, string> Args()
    {
        var a = Environment.GetCommandLineArgs();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < a.Length - 1; i++) if (a[i].StartsWith("-sme6", StringComparison.OrdinalIgnoreCase)) map[a[i].Substring(5)] = a[i + 1];
        return map;
    }

    static string Arg(Dictionary<string, string> a, string key, string fallback) => a.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    static List<T> Parse<T>(string csv) where T : struct
    {
        var list = new List<T>();
        foreach (var part in csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = part.Trim();
            if (!Enum.TryParse(p, false, out T v) || !Enum.IsDefined(typeof(T), v) || int.TryParse(p, out _)) throw new ArgumentException($"{typeof(T).Name} 값 '{p}' 해석 불가");
            if (!list.Contains(v)) list.Add(v);
        }
        if (list.Count == 0) throw new ArgumentException($"{typeof(T).Name} 선택이 비어 있음");
        return list;
    }

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
    static bool IsInside(string root, string path) => (Full(path) + Path.DirectorySeparatorChar).StartsWith(Full(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    static bool Overlaps(string a, string b) => IsInside(a, b) || IsInside(b, a);

    static string Sha256(string path)
    {
        using (var sha = SHA256.Create())
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
}
