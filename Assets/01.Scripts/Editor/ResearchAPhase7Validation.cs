using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchA;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 7 연구 A 검증·빠른 측정 배치. 실행:
///   Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchAPhase7Validation.RunPhase7
///     -sme7InputRoot &lt;발행 루트(읽기 전용, V2/ 포함)&gt; -sme7ReportRoot &lt;보고 경로&gt; [-sme7Mode Verify|Measure|Both|Regression] [-sme7Version V1|V2|Both]
///     [-sme7Scales S100] [-sme7Complexities C3_High] [-sme7Engines SQLiteNative/Relational,LiteDB,...] [-sme7Shapes Relational,...] [-sme7Cases A-01,A-02,...,A-10]
///     [-sme7Distribution FixedV1] [-sme7QueryWarmup 2] [-sme7QueryMeasure 8] [-sme7BulkWarmup 1] [-sme7BulkMeasure 3] [-sme7BudgetSeconds 600]
///     [-sme7V1Root &lt;V1 StreamingAssets(읽기 전용)&gt;] [-sme7V1Complexities C2_Mid] [-sme7Source "..."]
/// 종료 코드: 0 = 선택한 필수 검증 전부 통과, 1 = 실패 존재, 2 = 입력/예외 오류, 3 = 예산 초과·NotStarted·Missing 항목 존재.
/// </summary>
public static class ResearchAPhase7Validation
{
    const int Seed = 42;
    static readonly string[] AllCases = { "A-01", "A-02", "A-03", "A-04", "A-05", "A-06", "A-07", "A-08", "A-09", "A-10" };
    static readonly string[] AllEngines = MasterEngines.EngineNames;
    static readonly (string id, string label)[] Representative =
    {
        ("A-02", "item 중간"), ("A-04", "Weapon/Rare+/Lv<=40"), ("A-05", "price ASC,id ASC"), ("A-06", "효과 다수"), ("A-07", "중간 퀘스트"), ("A-08", "가격 단건"), ("A-09", "집계"),
    };

    sealed class Options
    {
        public string Mode, Version; public HashSet<string> Engines, Cases; public HashSet<DataShape> Shapes; public int QWarm, QMeas, BWarm, BMeas; public string V1Root; public List<DataComplexity> V1Complexities;
        public bool Measure => Mode == "Measure" || Mode == "Both";
        public bool Verify => Mode != "Measure";
        public bool Has(string c) => Cases.Count == 0 || Cases.Contains(c);
    }

    static int passed, failed, notStarted, timedOut, missing, unsupported;
    static readonly StringBuilder log = new StringBuilder();
    static string runId, runDir, logPath, scratchRoot;
    static Stopwatch budget; static double budgetSeconds;
    static readonly Dictionary<(DataScale, DataComplexity), (string hash, int total, SortedDictionary<string, int> counts, string datasetId)> masterFp = new Dictionary<(DataScale, DataComplexity), (string, int, SortedDictionary<string, int>, string)>();

    public static void RunPhase7()
    {
        int exit;
        passed = failed = notStarted = timedOut = missing = unsupported = 0;
        log.Clear(); masterFp.Clear(); currentRows = null; logPath = null;
        runId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        budget = Stopwatch.StartNew();
        try
        {
            var args = Args();
            string inputRoot = Full(Arg(args, "InputRoot", null) ?? throw new ArgumentException("-sme7InputRoot 필요"));
            string reportRoot = Full(Arg(args, "ReportRoot", null) ?? throw new ArgumentException("-sme7ReportRoot 필요"));
            string mode = Arg(args, "Mode", "Verify"), version = Arg(args, "Version", "V2");
            if (mode != "Verify" && mode != "Measure" && mode != "Both" && mode != "Regression") throw new ArgumentException("-sme7Mode는 Verify|Measure|Both|Regression");
            if (version != "V1" && version != "V2" && version != "Both") throw new ArgumentException("-sme7Version은 V1|V2|Both");
            if (Arg(args, "Distribution", "FixedV1") != "FixedV1") throw new ArgumentException("Phase 7은 FixedV1만 지원");
            var scales = Parse<DataScale>(Arg(args, "Scales", "S100")); var complexities = Parse<DataComplexity>(Arg(args, "Complexities", "C3_High"));
            budgetSeconds = double.Parse(Arg(args, "BudgetSeconds", "600"), CultureInfo.InvariantCulture);
            HashSet<string> Set(string key) => new HashSet<string>(Arg(args, key, "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
            var opt = new Options
            {
                Mode = mode, Version = version, Engines = Set("Engines"), Cases = Set("Cases"), QWarm = int.Parse(Arg(args, "QueryWarmup", "2")), QMeas = int.Parse(Arg(args, "QueryMeasure", "8")),
                BWarm = int.Parse(Arg(args, "BulkWarmup", "1")), BMeas = int.Parse(Arg(args, "BulkMeasure", "3")), V1Root = Arg(args, "V1Root", null),
                Shapes = Arg(args, "Shapes", "").Length == 0 ? new HashSet<DataShape>(Enum.GetValues(typeof(DataShape)).Cast<DataShape>()) : new HashSet<DataShape>(Parse<DataShape>(Arg(args, "Shapes", ""))),
                V1Complexities = Parse<DataComplexity>(Arg(args, "V1Complexities", "C2_Mid")),
            };
            foreach (var c in opt.Cases) if (!AllCases.Contains(c, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"알 수 없는 케이스 '{c}'");
            if (opt.QWarm < 0 || opt.QMeas < 1 || opt.BWarm < 0 || opt.BMeas < 1) throw new ArgumentException("반복 횟수 범위 오류");
            if (double.IsNaN(budgetSeconds) || double.IsInfinity(budgetSeconds) || budgetSeconds <= 0 || budgetSeconds > int.MaxValue / 1000d) throw new ArgumentException("시간 예산 범위 오류");
            ValidateEngines(opt);
            string source = Arg(args, "Source", "-");

            if (!Directory.Exists(V2DatasetPath.V2Root(inputRoot)) && version != "V1") throw new DirectoryNotFoundException("입력 V2 루트 없음: " + V2DatasetPath.V2Root(inputRoot));
            foreach (var forbidden in new[] { inputRoot, Full(Application.streamingAssetsPath), Full(Application.dataPath), opt.V1Root == null ? null : Full(opt.V1Root) })
                if (forbidden != null && Overlaps(forbidden, reportRoot)) throw new ArgumentException($"보고 경로가 보호 경로와 겹침: {reportRoot} ↔ {forbidden}");
            runDir = Path.Combine(reportRoot, runId); Directory.CreateDirectory(runDir);
            logPath = Path.Combine(runDir, "phase7.log"); scratchRoot = Path.Combine(runDir, "scratch"); Directory.CreateDirectory(scratchRoot);
            Log($"[Phase7] run {runId}, 모드 {mode}, 버전 {version}, 입력 {inputRoot} (읽기 전용), 보고 {runDir}, 예산 {budgetSeconds}s, 소스 {source}");

            var sections = new JArray();
            string before = version == "V1" ? null : Listing(V2DatasetPath.V2Root(inputRoot), out int beforeCount);
            string v1Before = version == "V2" ? null : Listing(Full(opt.V1Root ?? throw new ArgumentException("V1 회귀에는 -sme7V1Root 필요")), out int v1BeforeCount);
            if (version != "V1" && opt.Verify)
            {
                var reg = RunRegression(opt); sections.Add(reg);
            }
            if (version != "V1" && mode != "Regression")
                foreach (var scale in scales) foreach (var cx in complexities) sections.Add(RunV2Dataset(inputRoot, scale, cx, opt));
            sections.Add(CrossScaleMaster(scales, complexities));
            if (version != "V2") sections.Add(RunV1(opt, scales));
            string after = version == "V1" ? null : Listing(V2DatasetPath.V2Root(inputRoot), out int afterCount);
            string v1After = version == "V2" ? null : Listing(Full(opt.V1Root), out int v1AfterCount);
            bool listingSame = before == after && v1Before == v1After;
            Log($"[Phase7] 발행 파일 목록(경로·크기·수정시각) 전후 동일: {listingSame}");
            if (!listingSame) { failed++; Log("  [FAIL] 입력 V2 루트 파일 목록이 실행 전후 다름"); }

            var report = new JObject
            {
                ["RunId"] = runId, ["Mode"] = mode, ["Version"] = version, ["Source"] = source, ["UnityVersion"] = Application.unityVersion, ["OS"] = SystemInfo.operatingSystem, ["CPU"] = SystemInfo.processorType, ["Threads"] = SystemInfo.processorCount,
                ["Passed"] = passed, ["Failed"] = failed, ["Unsupported"] = unsupported, ["Missing"] = missing, ["NotStarted"] = notStarted, ["TimedOut"] = timedOut, ["ElapsedSeconds"] = budget.Elapsed.TotalSeconds,
                ["InputListingUnchanged"] = listingSame, ["InputListingDigest"] = before == null ? null : Sha256Text(before),
                ["V1InputListingUnchanged"] = v1Before == v1After, ["V1InputListingDigest"] = v1Before == null ? null : Sha256Text(v1Before),
                ["Options"] = JObject.FromObject(new { opt.QWarm, opt.QMeas, opt.BWarm, opt.BMeas, Cases = opt.Cases.ToArray(), Engines = opt.Engines.ToArray(), Shapes = opt.Shapes.Select(s => s.ToString()).ToArray() }),
                ["Notes"] = "짧은 프로파일의 실측값은 최종 논문용 성능 결론이 아니다. S100/S1K는 동일 MasterProfile(RuntimeDefaultV1)을 공유하므로 Master 규모 추세로 해석하지 않는다.",
                ["Sections"] = sections,
            };
            File.WriteAllText(Path.Combine(runDir, "phase7-report.json"), report.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(runDir, "phase7-report.md"), Markdown(report), new UTF8Encoding(false));
            try { if (Directory.Exists(scratchRoot)) Directory.Delete(scratchRoot, true); } catch (Exception ex) { Log("[Phase7] scratch 정리 실패: " + ex.Message); }
            exit = failed > 0 ? 1 : (timedOut + notStarted + missing > 0 ? 3 : 0);
            Log($"[Phase7] 결과: 통과 {passed}, 실패 {failed}, 미지원 {unsupported}, Missing {missing}, 미실행 {notStarted}, 시간초과 {timedOut}, 종료 코드 {exit}");
            Debug.Log(log.ToString());
        }
        catch (Exception ex) { Log("[Phase7] 예상 밖 예외: " + ex); Debug.LogError(log.ToString()); exit = 2; }
        if (Application.isBatchMode) EditorApplication.Exit(exit);
    }

    static bool OverBudget() => budget.Elapsed.TotalSeconds >= budgetSeconds;

    static CancellationTokenSource RemainingBudget()
    {
        var cts = new CancellationTokenSource();
        double remaining = budgetSeconds - budget.Elapsed.TotalSeconds;
        if (remaining <= 0) cts.Cancel();
        else cts.CancelAfter(TimeSpan.FromSeconds(remaining));
        return cts;
    }

    // 행 기록: Status = Pass|Fail|Unsupported|Missing|NotStarted|Skipped|Timeout|Cancelled
    static JArray currentRows;
    static JObject Add(JArray rows, string caseId, string version, string dataset, string path, string status, string detail, JObject extra = null)
    {
        rows = rows ?? currentRows ?? new JArray();
        var r = new JObject { ["Case"] = caseId, ["DataVersion"] = version, ["Dataset"] = dataset, ["Path"] = path, ["Status"] = status, ["Detail"] = detail };
        if (extra != null) foreach (var p in extra.Properties()) r[p.Name] = p.Value;
        rows.Add(r);
        switch (status) { case "Pass": passed++; break; case "Fail": failed++; break; case "Unsupported": unsupported++; break; case "Missing": missing++; break; case "NotStarted": notStarted++; break; case "Timeout": timedOut++; break; }
        Log($"  [{status}] {caseId} {path} {dataset}: {detail}");
        return r;
    }

    // ---------------- 회귀(엄격 비교·A-10·소형 fixture·가짜 비교군) ----------------

    static JObject RunRegression(Options opt)
    {
        var rows = new JArray(); currentRows = rows;
        Log("[Phase7] ===== 엄격 비교·A-10·소형 fixture 회귀");
        if (OverBudget())
        {
            foreach (string id in new[] { "STRICT", "REPORT", "SELECTION" }) Add(rows, id, "V2", "-", null, "NotStarted", "예산 초과");
            foreach (string path in new[] { "SQLiteNative/Relational", "SQLiteORM/Relational", "SQLiteNative/Document", "SQLiteORM/Document", "LiteDB/Relational" })
                Add(rows, "TINY", MTiny.Name, "-", path, "NotStarted", "예산 초과");
            foreach (string mode in new[] { "value", "order", "type", "drop", "BenchmarkLogger.QueryStatusFor" })
                Add(rows, "FAKE", "V2", "tiny", mode, "NotStarted", "예산 초과");
            Add(rows, "FAKE-MEASURE", "V2", "tiny", "second repetition", "NotStarted", "예산 초과");
            if (opt.Has("A-10")) RunA10(rows, opt);
            currentRows = null;
            return new JObject { ["Section"] = "Regression", ["Rows"] = rows };
        }
        var errs = MStrictRegression.Run();
        Add(rows, "STRICT", "V2", "-", "MStrict/MResultAdapter", errs.Count == 0 ? "Pass" : "Fail", errs.Count == 0 ? "변조·기준 구현·A-10 계약 자체 점검 통과" : string.Join(" / ", errs));
        var sameNames = new Dictionary<string, string> { [Path.Combine(scratchRoot, "SQLite", "Relational", "same.db")] = "sqlite", [Path.Combine(scratchRoot, "LiteDB", "Relational", "same.db")] = "lite" };
        var restoredHashes = JObject.Parse(FileHashes(sameNames).ToString(Formatting.None));
        Add(rows, "REPORT", "V2", "-", "SHA-256 map", sameNames.All(kv => (string)restoredHashes[kv.Key] == kv.Value) && restoredHashes.Count == 2 ? "Pass" : "Fail", "포맷별 동일 파일명은 전체 경로로 유일하게 기록·직렬화");
        var invalid = new Options { Version = "V2", Engines = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Unknown" }, Shapes = new HashSet<DataShape> { DataShape.Relational } };
        bool badName = false, badShape = false;
        try { ValidateEngines(invalid); } catch (ArgumentException) { badName = true; }
        invalid.Engines.Clear(); invalid.Engines.Add("SQLiteNative/Document");
        try { ValidateEngines(invalid); } catch (ArgumentException) { badShape = true; }
        invalid.Engines.Clear(); invalid.Engines.Add("SQLiteNative/Relational"); ValidateEngines(invalid);
        Add(rows, "SELECTION", "V2", "-", "Engine filter", badName && badShape && SelectPaths(invalid).Count == 1 ? "Pass" : "Fail", "알 수 없는 엔진·Shape 충돌 거부 및 유효 경로 1개 확인");
        string dir = Path.Combine(scratchRoot, "tiny");
        foreach (var (kind, engines) in new[] { ("SQLiteRelational", new[] { "SQLiteNative", "SQLiteORM" }), ("SQLiteDocument", new[] { "SQLiteNative", "SQLiteORM" }), ("LiteDB", new[] { "LiteDB" }) })
        {
            if (OverBudget()) { foreach (var e in engines) Add(rows, "TINY", MTiny.Name, kind, e, "NotStarted", "예산 초과"); continue; }
            string path = MTiny.Write(dir, kind);
            var shape = kind == "SQLiteDocument" ? DataShape.Document : DataShape.Relational;
            foreach (var engine in engines)
            {
                if (OverBudget()) { Add(rows, "TINY", MTiny.Name, kind, engine, "NotStarted", "예산 초과"); continue; }
                using (var session = new MasterQuerySession(MasterEngines.Open(engine, shape, path)))
                {
                    var bad = new List<string>();
                    foreach (var (q, want) in MTiny.Cases())
                    {
                        var actual = session.ExecuteForVerification(MasterEngines.Spec(q));
                        string d = MResultAdapter.Compare(MasterQuerySession.ToQueryResult(want, q), actual, q);
                        if (d != null) bad.Add($"{q.Id} {q.Label}: {d}");
                    }
                    Add(rows, "TINY", MTiny.Name, kind, engine + "/" + shape, bad.Count == 0 ? "Pass" : "Fail", bad.Count == 0 ? $"{MTiny.Cases().Count}개 사례(동점·Int32 초과 합계·끊어진 FK·효과 없는 보상·없는 키) 수동 기대값 일치" : string.Join(" / ", bad));
                }
            }
        }
        // 가짜 비교군: 다른 값을 내는 엔진이 검증에서 걸리고 유효 측정 집계에서 빠지는지
        string tinyPath = MTiny.Write(dir, "SQLiteRelational");
        var master = MTiny.Master();
        var statuses = new List<string>();
        foreach (var mode in new[] { "value", "order", "type", "drop" })
        {
            if (OverBudget()) { Add(rows, "FAKE", "V2", "tiny", mode, "NotStarted", "예산 초과"); continue; }
            using (var session = new MasterQuerySession(new FakeWrongBackend(MasterEngines.Open("SQLiteNative", DataShape.Relational, tinyPath), mode)))
            {
                var q = MTiny.Cases().First(c => c.q.Label == "동점 price ASC,id ASC").q;
                var expected = MasterQuerySession.ToQueryResult(MReference.Run(master, q), q);
                var actual = session.ExecuteForVerification(MasterEngines.Spec(q));
                bool verificationPassed = MResultAdapter.Compare(expected, actual, q) == null;
                string status = MMeasureGate.Status(verificationPassed, true); statuses.Add(status);
                Add(rows, "FAKE", "V2", "tiny", session.FormatName, !verificationPassed && status == "VerificationFailed" && !MMeasureGate.CountsInValidAggregate(status) ? "Pass" : "Fail",
                    $"가짜 비교군 '{mode}': 검증 {(verificationPassed ? "통과(잘못됨)" : "실패 감지")}, 로그 상태 {status}, 유효 성능 집계 포함 {MMeasureGate.CountsInValidAggregate(status)}");
            }
        }
        if (OverBudget()) Add(rows, "FAKE-MEASURE", "V2", "tiny", "second repetition", "NotStarted", "예산 초과");
        else
        {
            using (var session = new MasterQuerySession(new FakeWrongBackend(MasterEngines.Open("SQLiteNative", DataShape.Relational, tinyPath), "value", failOnCall: 3)))
            using (var limit = RemainingBudget())
            {
                var q = MTiny.Cases().First(c => c.q.Label == "동점 price ASC,id ASC").q;
                var spec = MasterEngines.Spec(q);
                var expected = MasterQuerySession.ToQueryResult(MReference.Run(master, q), q);
                bool prePass = MResultAdapter.Compare(expected, session.ExecuteForVerification(spec), q) == null;
                var stats = MeasureChecked(session, spec, q, expected, 0, 3, limit.Token, out string mismatch);
                string status = MMeasureGate.Status(mismatch == null, stats.IsSuccess);
                Add(rows, "FAKE-MEASURE", "V2", "tiny", session.FormatName, stats.IsCanceled ? "Timeout" : prePass && stats.Iterations == 1 && status == "VerificationFailed" && !MMeasureGate.CountsInValidAggregate(status) ? "Pass" : "Fail", "사전 검증과 첫 측정은 정상, 두 번째 실제 반복의 잘못된 값이 측정 집계에서 제외됨");
            }
        }
        Add(rows, "FAKE", "V2", "tiny", "BenchmarkLogger.QueryStatusFor", statuses.Count != 4 ? "NotStarted" : statuses.All(s => s == "VerificationFailed") && BenchmarkLogger.QueryStatusFor(true) == "Success" ? "Pass" : "Fail",
            "BenchmarkTestManager가 쓰는 상태 결정(true→Success, false→VerificationFailed) 확인");
        // A-10 fixture: 6개 저장 조합 × 9 경로 + 손상 경계
        if (opt.Has("A-10")) RunA10(rows, opt);
        currentRows = null;
        return new JObject { ["Section"] = "Regression", ["DataVersion"] = "V2 + " + MasterAttributeFixture.Name + " + " + MTiny.Name, ["Rows"] = rows };
    }

    static void RunA10(JArray rows, Options opt)
    {
        string dir = Path.Combine(scratchRoot, "a10"); var expected = MasterAttributeFixture.Expected();
        foreach (var format in new[] { "SQLite", "LiteDB" })
            foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
            {
                if (!opt.Shapes.Contains(shape)) continue;
                var selected = (format == "SQLite" ? new[] { "SQLiteNative", "SQLiteORM" } : new[] { "LiteDB" }).Where(e => EngineSelected(opt, e, shape)).ToArray();
                if (selected.Length == 0) continue;
                if (OverBudget()) { foreach (var e in selected) Add(rows, "A-10", MasterAttributeFixture.Name, format + "/" + shape, e + "/" + shape, "NotStarted", "예산 초과"); continue; }
                MasterAttributeFixture.Build(dir, format, shape);
                string path = Path.Combine(dir, MasterAttributeFixture.FileName(format, shape));
                foreach (var engine in selected)
                {
                    if (OverBudget()) { Add(rows, "A-10", MasterAttributeFixture.Name, format + "/" + shape, engine + "/" + shape, "NotStarted", "예산 초과"); continue; }
                    try
                    {
                        var sw = Stopwatch.StartNew(); var actual = MasterAttributeFixture.Read(engine, path, shape); double ms = sw.Elapsed.TotalMilliseconds;
                        string d = MStrict.Compare(expected, actual);
                        Add(rows, "A-10", MasterAttributeFixture.Name, format + "/" + shape, engine + "/" + shape, d == null ? "Pass" : "Fail", d ?? $"{expected.Rows.Count}개 요청(0·false·0.0·\"0\"·null·누락·Int64 9007199254740993) typed 결과 일치", new JObject { ["Rows"] = actual.Rows.Count, ["ElapsedMs"] = ms });
                    }
                    catch (Exception ex) { Add(rows, "A-10", MasterAttributeFixture.Name, format + "/" + shape, engine + "/" + shape, "Fail", ex.GetType().Name + ": " + ex.Message); }
                }
            }
        if (OverBudget()) Add(rows, "A-10", MasterAttributeFixture.Name, "corruption", "SQLite Native/ORM + LiteDB", "NotStarted", "예산 초과");
        else
        {
            var corrupt = MasterAttributeFixture.CorruptionCheck(dir);
            Add(rows, "A-10", MasterAttributeFixture.Name, "corruption", "SQLite Native/ORM + LiteDB", corrupt.Count == 0 ? "Pass" : "Fail", corrupt.Count == 0 ? "슬롯·Boolean·태그·명시적 Null 필드 누락·키·소유자 변조 모두 거부" : "거부되지 않은 변조: " + string.Join(", ", corrupt));
        }
    }

    // ---------------- V2 데이터셋 ----------------

    static readonly (V2StorageFormat Format, DataShape Shape)[] Stores =
    {
        (V2StorageFormat.SQLite, DataShape.Relational), (V2StorageFormat.SQLite, DataShape.Document), (V2StorageFormat.SQLite, DataShape.Sparse),
        (V2StorageFormat.LiteDB, DataShape.Relational), (V2StorageFormat.LiteDB, DataShape.Document), (V2StorageFormat.LiteDB, DataShape.Sparse),
    };

    static List<(string engine, DataShape shape)> SelectPaths(Options opt)
    {
        var list = new List<(string, DataShape)>();
        foreach (var e in AllEngines)
            foreach (DataShape s in Enum.GetValues(typeof(DataShape)))
            {
                if (!opt.Shapes.Contains(s)) continue;
                if (opt.Engines.Count > 0 && !opt.Engines.Contains(e) && !opt.Engines.Contains(e + "/" + s)) continue;
                list.Add((e, s));
            }
        return list;
    }

    static bool EngineSelected(Options opt, string engine, DataShape shape) =>
        opt.Shapes.Contains(shape) && (opt.Engines.Count == 0 || opt.Engines.Contains(engine) || opt.Engines.Contains(engine + "/" + shape));

    static void ValidateEngines(Options opt)
    {
        var engines = AllEngines.Concat(opt.Version == "V2" ? Array.Empty<string>() : new[] { "RocksDB" }).ToArray();
        foreach (var requested in opt.Engines)
            if (!engines.Any(e => requested.Equals(e, StringComparison.OrdinalIgnoreCase) || opt.Shapes.Any(s => requested.Equals(e + "/" + s, StringComparison.OrdinalIgnoreCase))))
                throw new ArgumentException($"알 수 없거나 선택한 Shape와 충돌하는 엔진 '{requested}'");
        if (opt.Version != "V1" && SelectPaths(opt).Count == 0) throw new ArgumentException("선택된 V2 엔진/Shape 경로 없음");
        if (opt.Version != "V2" && !engines.Any(e => opt.Shapes.Any(s => EngineSelected(opt, e, s)))) throw new ArgumentException("선택된 V1 엔진/Shape 경로 없음");
    }

    static void MarkPending(JArray rows, string label, string path, Options opt, List<MQuery> cases, DataComplexity cx, string status, string reason)
    {
        if (opt.Has("A-01")) Add(rows, "A-01", "V2", label, path, status, reason);
        if (cases == null)
        {
            var unavailable = UnsupportedCases(cx).ToDictionary(u => u.id, u => u.reason);
            unavailable["A-10"] = "발행 V2 Master에 가변 속성 모델 없음";
            foreach (string id in AllCases.Skip(1).Where(opt.Has))
            {
                bool unsupportedCase = unavailable.TryGetValue(id, out string why);
                Add(rows, id, "V2", label, path, unsupportedCase ? "Unsupported" : status, unsupportedCase ? why : reason, new JObject { ["PlanScope"] = "CaseFamily" });
            }
            return;
        }
        foreach (var q in cases.Where(q => opt.Has(q.Id))) Add(rows, q.Id, "V2", label, path, status, q.Label + ": " + reason);
        foreach (var u in UnsupportedCases(cx).Where(u => opt.Has(u.id))) Add(rows, u.id, "V2", label, path, "Unsupported", u.reason);
        if (opt.Has("A-10")) Add(rows, "A-10", "V2", label, path, "Unsupported", "발행 V2 Master에 가변 속성 모델 없음");
    }

    static JObject RunV2Dataset(string inputRoot, DataScale scale, DataComplexity cx, Options opt)
    {
        var spec = new CanonicalDataSpec { RuntimeScale = scale, Complexity = cx, MasterProfile = MasterProfile.RuntimeDefaultV1, DataSeed = Seed, Distribution = DistributionProfile.FixedV1 };
        string datasetId = CanonicalDataGenerator.ComputeDatasetId(spec); string label = $"{scale}/{cx}";
        var rows = new JArray(); currentRows = rows;
        Log($"[Phase7] ===== V2 {label} ({datasetId})");
        var paths = SelectPaths(opt);
        var needed = new HashSet<(V2StorageFormat, DataShape)>(paths.Select(p => (p.engine == "LiteDB" ? V2StorageFormat.LiteDB : V2StorageFormat.SQLite, p.shape)));
        var artifacts = new Dictionary<(V2StorageFormat, DataShape), V2Artifact>(); var shaBefore = new Dictionary<string, string>();
        CanonicalDataSet reference = null; string refHash = null;
        foreach (var store in Stores.Where(needed.Contains))
        {
            if (OverBudget()) { Add(rows, "DATA", "V2", label, store.Format + "/" + store.Shape, "NotStarted", "시간 예산 초과"); continue; }
            string dir = V2DatasetPath.ArtifactDirectory(inputRoot, store.Format, store.Shape, scale.ToString(), datasetId);
            if (!Directory.Exists(dir)) { Add(rows, "DATA", "V2", label, store.Format + "/" + store.Shape, "Missing", "발행물 없음(새로 발행하지 않음): " + dir); continue; }
            try
            {
                foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase))) shaBefore[f] = Sha256(f);
                var a = V2DatasetBuilder.VerifyPublished(dir, store.Format, store.Shape);
                artifacts[store] = a;
                string mh = MasterHash.Compute(cx, a.Restored.Master);
                if (reference == null) { reference = a.Restored; refHash = mh; }
                Add(rows, "DATA", "V2", label, store.Format + "/" + store.Shape, mh == refHash ? "Pass" : "Fail", $"VerifyPublished 통과, CanonicalHash {Short(a.RestoredHash)}, MasterHashV1 {Short(mh)}{(mh == refHash ? "" : " (다른 저장 조합과 불일치)")}");
            }
            catch (Exception ex) { Add(rows, "DATA", "V2", label, store.Format + "/" + store.Shape, "Fail", "VerifyPublished 실패: " + ex.Message); }
        }
        var section = new JObject { ["Section"] = "V2", ["DataVersion"] = "V2", ["Scale"] = scale.ToString(), ["Complexity"] = cx.ToString(), ["DatasetId"] = datasetId, ["Seed"] = Seed, ["Distribution"] = "FixedV1", ["Rows"] = rows };
        if (reference == null)
        {
            string state = OverBudget() ? "NotStarted" : "Missing";
            foreach (var (engine, shape) in paths) MarkPending(rows, label, engine + "/" + shape, opt, null, cx, state, "검증된 입력 없음");
            RecordPreservation(rows, section, label, shaBefore);
            currentRows = null;
            return section;
        }

        var master = reference.Master; var counts = MasterHash.Counts(master); int total = counts.Values.Sum();
        var inactive = MasterHash.InactiveNotEmpty(master, cx);
        int expectTotal = cx == DataComplexity.C1_Low ? 5600 : cx == DataComplexity.C2_Mid ? 13500 : 19800;
        masterFp[(scale, cx)] = (refHash, total, counts, datasetId);
        section["Master"] = JObject.FromObject(new { MasterProfile = "RuntimeDefaultV1", RuntimeScale = scale.ToString(), RuntimeEntityCount = (int)scale, MasterRecordCount = total, MasterModelCounts = counts, MasterHashV1 = refHash, CanonicalHash = artifacts.Values.First().RestoredHash });
        Add(rows, "MASTER", "V2", label, null, total == expectTotal && inactive.Count == 0 ? "Pass" : "Fail", $"Master {total}행 (기대 {expectTotal}), 비활성 모델 비어 있음 {inactive.Count == 0}, MasterHashV1 {Short(refHash)}");

        var cases = MCases.Build(master, cx);
        var expectedCache = cases.ToDictionary(q => q, q => MasterQuerySession.ToQueryResult(MReference.Run(master, q), q));
        foreach (var (engine, shape) in paths)
        {
            var store = (engine == "LiteDB" ? V2StorageFormat.LiteDB : V2StorageFormat.SQLite, shape);
            string pathName = engine + "/" + shape;
            if (OverBudget()) { MarkPending(rows, label, pathName, opt, cases, cx, "NotStarted", "예산 초과"); continue; }
            if (!artifacts.TryGetValue(store, out var art)) { MarkPending(rows, label, pathName, opt, cases, cx, "Missing", "발행물 없음"); continue; }
            try { RunPath(rows, label, engine, shape, art, cx, master, reference, cases, expectedCache, opt); }
            catch (Exception ex) { Add(rows, "PATH", "V2", label, pathName, "Fail", "경로 실행 예외: " + ex.GetType().Name + ": " + ex.Message); }
            if (opt.Has("A-10")) Add(rows, "A-10", "V2", label, pathName, "Unsupported", "발행 V2 Master에는 가변 속성 모델이 없다(Runtime EntityAttribute는 Master가 아님). A-10은 MasterAttributeFixtureV1에서만 검증");
        }
        RecordPreservation(rows, section, label, shaBefore);
        currentRows = null;
        return section;
    }

    static void RecordPreservation(JArray rows, JObject section, string label, Dictionary<string, string> before)
    {
        int same = before.Count(kv => File.Exists(kv.Key) && Sha256(kv.Key) == kv.Value);
        Add(rows, "PRESERVE", "V2", label, null, before.Count == 0 ? "Skipped" : same == before.Count ? "Pass" : "Fail", $"사용한 발행 파일 {before.Count}개 중 {same}개 SHA-256 실행 전후 동일");
        section["UsedFileSha256"] = FileHashes(before);
    }

    static void RunPath(JArray rows, string label, string engine, DataShape shape, V2Artifact art, DataComplexity cx, MasterData masterRef, CanonicalDataSet reference,
        List<MQuery> cases, Dictionary<MQuery, QueryResult> expectedCache, Options opt)
    {
        string pathName = engine + "/" + shape;
        var sw = Stopwatch.StartNew();
        var backend = MasterEngines.Open(engine, shape, art.DbPath);
        double openMs = sw.Elapsed.TotalMilliseconds;
        var index = backend.IndexProfile();
        Add(rows, "OPEN", "V2", label, pathName, "Pass", $"읽기 전용 연결 {backend.ConnectMs:F2}ms (열기 전체 {openMs:F2}ms), 파일 {new FileInfo(art.DbPath).Length:N0}B, 인덱스 프로파일 I0_Minimal [{string.Join("; ", index)}]",
            new JObject { ["IndexProfile"] = "I0_Minimal", ["Indexes"] = JArray.FromObject(index), ["FileBytes"] = new FileInfo(art.DbPath).Length });
        using (var session = new MasterQuerySession(backend))
        {
            // A-01
            if (opt.Has("A-01"))
            {
                if (OverBudget()) Add(rows, "A-01", "V2", label, pathName, "NotStarted", "예산 초과");
                else RunBulk(rows, label, engine, shape, art.DbPath, cx, reference, opt);
            }

            foreach (var q in cases)
            {
                if (!opt.Has(q.Id)) continue;
                if (OverBudget()) { Add(rows, q.Id, "V2", label, pathName, "NotStarted", q.Label + ": 예산 초과"); continue; }
                var spec = MasterEngines.Spec(q); var extra = new JObject { ["Query"] = q.Label, ["Plan"] = backend.Plan(q) };
                try
                {
                    var swp = Stopwatch.StartNew(); session.Prepare(spec); extra["PrepareMs"] = swp.Elapsed.TotalMilliseconds;
                    swp.Restart(); var actual = session.ExecuteForVerification(spec); extra["VerifyExecMs"] = swp.Elapsed.TotalMilliseconds;
                    swp.Restart(); string diff = MResultAdapter.Compare(expectedCache[q], actual, q);
                    // 측정 경로가 같은 결과를 돌려주는지(측정 중에도 실제 결과 생성)
                    var meas = session.ExecuteForMeasurement(spec); string mdiff = diff == null ? MResultAdapter.Compare(actual, meas, q) : null;
                    extra["CompareMs"] = swp.Elapsed.TotalMilliseconds;
                    extra["ExpectedRows"] = expectedCache[q].Rows.Count; extra["ActualRows"] = actual.Rows?.Count ?? -1;
                    extra["VerificationPassed"] = diff == null && mdiff == null;
                    if (diff != null || mdiff != null) { extra["Status2"] = MMeasureGate.Status(false, true); Add(rows, q.Id, "V2", label, pathName, "Fail", q.Label + ": " + (diff ?? "측정 경로 결과가 검증 경로와 다름: " + mdiff), extra); continue; }
                    string detail = $"{q.Label}: {actual.Rows.Count}행 엄격 일치(컬럼·타입·값·순서·Scalar)";
                    if (opt.Measure && Representative.Any(x => x.id == q.Id && x.label == q.Label))
                    {
                        using (var limit = RemainingBudget())
                        {
                            var stats = MeasureChecked(session, spec, q, expectedCache[q], opt.QWarm, opt.QMeas, limit.Token, out string verificationError);
                            string status = stats.IsCanceled ? "Timeout" : MMeasureGate.Status(verificationError == null, stats.IsSuccess);
                            extra["Measure"] = Stats(stats); extra["MeasureStatus"] = status; extra["CountsInValidAggregate"] = MMeasureGate.CountsInValidAggregate(status);
                            extra["VerificationPassed"] = verificationError == null;
                            extra["MeasuredResultsVerified"] = stats.IsSuccess && verificationError == null;
                            Add(rows, q.Id, "V2", label, pathName, stats.IsCanceled ? "Timeout" : stats.IsSuccess ? "Pass" : "Fail", stats.IsSuccess ? detail : q.Label + ": " + (verificationError ?? stats.ErrorMessage), extra);
                        }
                    }
                    else Add(rows, q.Id, "V2", label, pathName, "Pass", detail, extra);
                }
                catch (Exception ex) { Add(rows, q.Id, "V2", label, pathName, "Fail", q.Label + ": 예외 " + ex.GetType().Name + ": " + ex.Message, extra); }
            }
            foreach (var u in UnsupportedCases(cx))
                if (opt.Has(u.id)) Add(rows, u.id, "V2", label, pathName, "Unsupported", u.reason);
        }
    }

    static BenchmarkQueryStats MeasureChecked(IQueryBenchmarkSession session, QuerySpec spec, MQuery query, QueryResult expected, int warmup, int iterations, CancellationToken token, out string verificationError)
    {
        string mismatch = null;
        var stats = BenchmarkRunner.MeasureQuerySession(session, spec, warmup, iterations, token, validateResult: actual =>
        {
            mismatch = MResultAdapter.Compare(expected, actual, query);
            if (mismatch != null) throw new InvalidOperationException("측정 결과 불일치: " + mismatch);
            token.ThrowIfCancellationRequested();
        });
        verificationError = mismatch;
        return stats;
    }

    static IEnumerable<(string id, string reason)> UnsupportedCases(DataComplexity cx)
    {
        if (cx < DataComplexity.C2_Mid) yield return ("A-06", $"{cx}에서는 ItemEffectLink·EffectDefinition 모델이 비활성(빈 목록)이라 아이템 효과 관계 조회 대상이 없음");
        if (cx < DataComplexity.C3_High) yield return ("A-07", $"{cx}에서는 QuestDefinition·QuestReward 모델이 비활성(빈 목록)이라 다중 관계 조회 대상이 없음");
    }

    static void RunBulk(JArray rows, string label, string engine, DataShape shape, string dbPath, DataComplexity cx, CanonicalDataSet reference, Options opt)
    {
        string pathName = engine + "/" + shape; var loader = new MasterLoader(engine, shape);
        var br = BenchmarkRunner.MeasureWithData(loader, dbPath, out MasterData loaded);
        if (loaded == null || br.FormatName.Contains("(FAILED"))
        { Add(rows, "A-01", "V2", label, pathName, "Fail", "적재 실패: " + br.FormatName); return; }
        var errors = MasterLoadCheck.Verify(loaded, reference, out string hash);
        var extra = new JObject { ["MasterHashV1"] = hash, ["LoadedRecords"] = loaded.TotalCount, ["FirstLoadMs"] = br.ExecutionTimeMs };
        if (errors.Count > 0) { Add(rows, "A-01", "V2", label, pathName, "Fail", string.Join(" / ", errors), extra); return; }
        var r = Add(rows, "A-01", "V2", label, pathName, "Pass", $"Master {loaded.TotalCount}행 적재, 모델별 건수·키·필드·MasterHashV1·Validator 일치 (첫 적재 {br.ExecutionTimeMs:F1}ms)", extra);
        if (!opt.Measure) return;
        string verificationFailure = null;
        int completed = 0;
        try
        {
            void Check(MasterData data)
            {
                if (data == null || data.TotalCount != loaded.TotalCount || MasterHash.Compute(cx, data) != hash)
                {
                    verificationFailure = "반복 적재 결과 MasterHashV1 또는 건수 불일치";
                    throw new InvalidOperationException(verificationFailure);
                }
            }
            for (int i = 0; i < opt.BWarm; i++) { if (OverBudget()) throw new OperationCanceledException(); Check(loader.LoadData(dbPath)); }
            var times = new List<double>(); var allocs = new List<long>(); long retained = 0; int g0 = 0, g1 = 0, g2 = 0; bool allocOk = true; string note = null;
            for (int i = 0; i < opt.BMeas; i++)
            {
                if (OverBudget()) throw new OperationCanceledException();
                var m = BenchmarkRunner.MeasureWithData(loader, dbPath, out MasterData d);
                if (d == null || m.FormatName.Contains("(FAILED")) throw new InvalidOperationException("측정 적재 실패");
                times.Add(m.ExecutionTimeMs); retained = Math.Max(retained, m.RetainedMemoryBytes); g0 += m.Gen0CollectionCount; g1 += m.Gen1CollectionCount; g2 += m.Gen2CollectionCount;
                allocOk &= m.AllocationMeasurementSupported; allocs.Add(m.TotalAllocatedBytes); note = m.AllocationMeasurementNote;
                Check(d);
                completed++;
                if (OverBudget()) throw new OperationCanceledException();
            }
            times.Sort();
            r["Measure"] = new JObject
            {
                ["WarmupIterations"] = opt.BWarm, ["MeasureIterations"] = opt.BMeas, ["Rows"] = loaded.TotalCount, ["AvgMs"] = times.Average(), ["MedianMs"] = times[times.Count / 2], ["MinMs"] = times[0], ["MaxMs"] = times[times.Count - 1],
                ["P95Ms"] = times[Math.Min(times.Count - 1, (int)Math.Ceiling(times.Count * 0.95) - 1)], ["P99Ms"] = times[times.Count - 1], ["PercentileNote"] = "반복이 적어 P95/P99는 최대에 가깝다",
                ["AllocationSupported"] = allocOk, ["AllocationNote"] = note, ["TotalAllocatedBytesPerLoad"] = allocOk ? (long)allocs.Average() : -1, ["RetainedBytesMax"] = retained, ["Gen0"] = g0, ["Gen1"] = g1, ["Gen2"] = g2,
                ["DataBytes"] = new FileInfo(dbPath).Length, ["VerificationHashChecked"] = true,
            };
            r["MeasureStatus"] = "Success"; r["CountsInValidAggregate"] = true;
        }
        catch (OperationCanceledException) { r["Status"] = "Timeout"; r["MeasureStatus"] = "Timeout"; r["CountsInValidAggregate"] = false; r["Detail"] = "반복 적재 예산 초과"; passed--; timedOut++; Log("  [Timeout] A-01 반복 적재 예산 초과"); }
        catch (Exception ex) { r["Status"] = "Fail"; r["MeasureStatus"] = MMeasureGate.Status(verificationFailure == null, false); r["CountsInValidAggregate"] = false; r["Detail"] = "측정 실패: " + ex.Message; passed--; failed++; Log("  [Fail] A-01 측정: " + ex.Message); }
        r["CompletedMeasureIterations"] = completed;
    }

    static JObject Stats(BenchmarkQueryStats s) => new JObject
    {
        ["Success"] = s.IsSuccess, ["Error"] = s.ErrorMessage, ["Iterations"] = s.Iterations, ["Rows"] = s.RowCount, ["AvgMs"] = s.AvgMs, ["MedianMs"] = s.MedianMs, ["MinMs"] = s.MinMs, ["P95Ms"] = s.P95Ms, ["P99Ms"] = s.P99Ms, ["MaxMs"] = s.MaxMs,
        ["AllocationSupported"] = s.AllocationMeasurementSupported, ["AllocationNote"] = s.AllocationMeasurementNote, ["AllocBytesPerOp"] = s.AllocBytesPerOp, ["TotalAllocatedBytes"] = s.TotalAllocatedBytes,
        ["Gen0"] = s.Gen0GcCount, ["Gen1"] = s.Gen1GcCount, ["Gen2"] = s.Gen2GcCount,
    };

    static JObject CrossScaleMaster(List<DataScale> scales, List<DataComplexity> complexities)
    {
        var rows = new JArray();
        foreach (var cx in complexities)
        {
            var have = scales.Where(s => masterFp.ContainsKey((s, cx))).ToList();
            if (have.Count < 2) continue;
            var h0 = masterFp[(have[0], cx)];
            bool same = have.All(s => masterFp[(s, cx)].hash == h0.hash && masterFp[(s, cx)].counts.SequenceEqual(h0.counts));
            Add(rows, "MASTER-XSCALE", "V2", cx.ToString(), string.Join(" vs ", have), same ? "Pass" : "Fail", $"{string.Join(", ", have.Select(s => $"{s}: {masterFp[(s, cx)].total}행 {Short(masterFp[(s, cx)].hash)}"))} — {(same ? "동일 Master(건수·MasterHashV1)" : "Master 지문 불일치")}. Master 규모 추세로 해석하지 않음");
        }
        return new JObject { ["Section"] = "Master 지문 S100/S1K 대조", ["Rows"] = rows };
    }

    // ---------------- V1 회귀 ----------------

    static JObject RunV1(Options opt, List<DataScale> scales)
    {
        var rows = new JArray(); currentRows = rows;
        Log("[Phase7] ===== V1 회귀 (격리 복제본)");
        string v1 = opt.V1Root ?? throw new ArgumentException("V1 회귀에는 -sme7V1Root 필요");
        v1 = Full(v1);
        var hashesBefore = new Dictionary<string, string>();
        foreach (var scale in scales)
            foreach (var cx in opt.V1Complexities)
                foreach (var shape in opt.Shapes)
                {
                    string baseName = $"GameData_{scale}_{cx}_{shape}", ds = $"{scale}/{cx}/{shape}";
                    string[] chosen = AllEngines.Concat(new[] { "RocksDB" }).Where(e => EngineSelected(opt, e, shape)).ToArray();
                    if (chosen.Length == 0) continue;
                    if (OverBudget())
                    {
                        foreach (var e in chosen)
                        {
                            foreach (char c in "ABCD") Add(rows, "V1-" + c, "V1", ds, e, "NotStarted", "예산 초과");
                            Add(rows, "V1-BULK", "V1", ds, e, "NotStarted", "예산 초과");
                        }
                        continue;
                    }
                    string sqliteSrc = Path.Combine(v1, "SQLite", shape.ToString(), scale.ToString(), baseName + ".db"), liteSrc = Path.Combine(v1, "LiteDB", shape.ToString(), scale.ToString(), baseName + ".db"), rocksSrc = Path.Combine(v1, "RocksDB", shape.ToString(), scale.ToString(), baseName);
                    string copyRoot = Path.Combine(scratchRoot, "v1", ds.Replace('/', '_'));
                    bool needSqlite = chosen.Contains("SQLiteNative") || chosen.Contains("SQLiteORM");
                    string sqlite = needSqlite ? Copy(sqliteSrc, Path.Combine(copyRoot, "SQLite", shape.ToString(), scale.ToString(), baseName + ".db"), hashesBefore) : null,
                           lite = chosen.Contains("LiteDB") ? Copy(liteSrc, Path.Combine(copyRoot, "LiteDB", shape.ToString(), scale.ToString(), baseName + ".db"), hashesBefore) : null,
                           rocks = chosen.Contains("RocksDB") ? CopyDir(rocksSrc, Path.Combine(copyRoot, "RocksDB", shape.ToString(), scale.ToString(), baseName), hashesBefore) : null;
                    foreach (var kv in new[] { ("SQLite", sqlite, needSqlite), ("LiteDB", lite, chosen.Contains("LiteDB")), ("RocksDB", rocks, chosen.Contains("RocksDB")) }) if (kv.Item3 && kv.Item2 == null) Add(rows, "V1-FILE", "V1", ds, kv.Item1, "Missing", "V1 발행물 없음");
                    var engines = new List<(string name, Func<IQueryBenchmarkSession> make)>();
                    if (sqlite != null && chosen.Contains("SQLiteNative")) engines.Add(("SQLite Native", () => new SqliteNativeQueryEngine(sqlite)));
                    if (sqlite != null && chosen.Contains("SQLiteORM")) engines.Add(("SQLite ORM", () => new SqliteORMQueryEngine(sqlite)));
                    if (lite != null) engines.Add(("LiteDB", () => new LiteDbQueryEngine(lite)));
                    if (rocks != null) engines.Add(("RocksDB", () => new RocksDbQueryEngine(rocks)));
                    foreach (char c in "ABCD")
                    {
                        string sql = ResearchSandboxQueryPresets.GetCaseQuery(shape, scale, cx, c);
                        if (string.IsNullOrEmpty(sql)) { Add(rows, "V1-" + c, "V1", ds, null, "Unsupported", "프리셋 없음"); continue; }
                        var parsed = QuerySpecParser.Parse(sql);
                        if (!parsed.IsSuccess) { Add(rows, "V1-" + c, "V1", ds, null, "Fail", "프리셋 SQL 해석 실패: " + parsed.ErrorMessage); continue; }
                        QueryResult baseline = null; string baselineName = null;
                        foreach (var (name, make) in engines)
                        {
                            if (OverBudget()) { Add(rows, "V1-" + c, "V1", ds, name, "NotStarted", "예산 초과"); continue; }
                            try
                            {
                                using (var session = make())
                                {
                                    var res = session.ExecuteForVerification(parsed.Spec);
                                    if (res == null || !res.IsSuccess) { Add(rows, "V1-" + c, "V1", ds, name, "Fail", $"V1 쿼리 실패: {res?.ErrorMessage} — {sql}"); continue; }
                                    string diff = null;
                                    if (baseline == null) { baseline = res; baselineName = name; } else res.IsEquivalentTo(baseline, parsed.Spec, out diff);
                                    var extra = new JObject { ["Sql"] = sql, ["Rows"] = res.Rows.Count, ["Baseline"] = baselineName };
                                    var r = Add(rows, "V1-" + c, "V1", ds, name, diff == null ? "Pass" : "Fail", diff == null ? $"{res.Rows.Count}행 (V1 비교 규칙, 기준 {baselineName})" : diff, extra);
                                    if (diff == null && opt.Measure)
                                    {
                                        using (var limit = RemainingBudget())
                                        {
                                            var st = BenchmarkRunner.MeasureQuerySession(session, parsed.Spec, 1, 3, limit.Token);
                                            r["Measure"] = Stats(st); r["MeasureStatus"] = st.IsCanceled ? "Timeout" : MMeasureGate.Status(true, st.IsSuccess);
                                            if (!st.IsSuccess) { r["Status"] = st.IsCanceled ? "Timeout" : "Fail"; passed--; if (st.IsCanceled) timedOut++; else failed++; }
                                        }
                                    }
                                }
                            }
                            catch (Exception ex) { Add(rows, "V1-" + c, "V1", ds, name, "Fail", "V1 예외: " + ex.GetType().Name + ": " + ex.Message); }
                        }
                    }
                    // 등록된 Bulk Load (복제본 루트)
                    if (BulkLoadRegistry.TryGetModule(shape, out var module))
                        foreach (var fmt in new[] { TargetFormat.SQLite_ORM, TargetFormat.SQLite_NativeC, TargetFormat.LiteDB, TargetFormat.RocksDB })
                        {
                            string eng = fmt == TargetFormat.SQLite_ORM ? "SQLiteORM" : fmt == TargetFormat.SQLite_NativeC ? "SQLiteNative" : fmt.ToString();
                            if (!chosen.Contains(eng)) continue;
                            if (OverBudget()) { Add(rows, "V1-BULK", "V1", ds, fmt.ToString(), "NotStarted", "예산 초과"); continue; }
                            try
                            {
                                var ctx = new BulkLoadContext { StreamingAssetsRoot = copyRoot, Shape = shape, Scale = scale, Complexity = cx };
                                if (module.TryMeasure(fmt, ctx, out var br)) Add(rows, "V1-BULK", "V1", ds, fmt.ToString(), br.FormatName != null && br.FormatName.Contains("FAILED") ? "Fail" : "Pass", $"{br.FormatName} {br.ExecutionTimeMs:F2}ms", new JObject { ["ExecutionMs"] = br.ExecutionTimeMs, ["AllocationSupported"] = br.AllocationMeasurementSupported });
                                else Add(rows, "V1-BULK", "V1", ds, fmt.ToString(), "Unsupported", "V1 BulkLoadRegistry에 등록되지 않은 조합");
                            }
                            catch (Exception ex) { Add(rows, "V1-BULK", "V1", ds, fmt.ToString(), "Fail", ex.GetType().Name + ": " + ex.Message); }
                        }
                    else Add(rows, "V1-BULK", "V1", ds, null, "Unsupported", "해당 Shape의 Bulk Load 모듈 없음");
                }
        int same = 0; foreach (var kv in hashesBefore) { if (File.Exists(kv.Key) ? Sha256(kv.Key) == kv.Value : false) same++; }
        Add(rows, "PRESERVE", "V1", "-", null, same == hashesBefore.Count ? "Pass" : "Fail", $"V1 원본 {hashesBefore.Count}개 파일 SHA-256 실행 전후 {same}개 동일 (RocksDB는 폴더 내 파일 단위)");
        currentRows = null;
        return new JObject { ["Section"] = "V1", ["DataVersion"] = "V1", ["Rows"] = rows, ["OriginalSha256"] = FileHashes(hashesBefore) };
    }

    static string Copy(string src, string dst, Dictionary<string, string> hashes)
    {
        if (!File.Exists(src)) return null;
        hashes[src] = Sha256(src); Directory.CreateDirectory(Path.GetDirectoryName(dst)); File.Copy(src, dst, true); return dst;
    }

    static string CopyDir(string src, string dst, Dictionary<string, string> hashes)
    {
        if (!Directory.Exists(src)) return null;
        foreach (var f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            hashes[f] = Sha256(f); string rel = f.Substring(src.Length).TrimStart('\\', '/'); string to = Path.Combine(dst, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Copy(f, to, true);
        }
        return dst;
    }

    // ---------------- 보고·공통 ----------------

    static string Markdown(JObject report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Phase 7 연구 A 검증 보고 — {report["RunId"]}\n");
        sb.AppendLine($"모드 {report["Mode"]}, 버전 {report["Version"]}, 통과 {report["Passed"]}, 실패 {report["Failed"]}, 미지원 {report["Unsupported"]}, Missing {report["Missing"]}, 미실행 {report["NotStarted"]}, 시간초과 {report["TimedOut"]}, 경과 {((double)report["ElapsedSeconds"]):F1}s\n");
        sb.AppendLine($"Unity {report["UnityVersion"]}, {report["OS"]}, {report["CPU"]} ×{report["Threads"]}. {report["Notes"]}\n");
        foreach (JObject s in report["Sections"])
        {
            sb.AppendLine($"## {s["Section"]} {s["Scale"]}/{s["Complexity"]} {s["DatasetId"]}\n");
            if (s["Master"] != null) sb.AppendLine($"Master: {s["Master"]}\n");
            sb.AppendLine("| 케이스 | 경로 | 상태 | 비고 | 측정 |\n| --- | --- | --- | --- | --- |");
            foreach (JObject r in s["Rows"])
            {
                var m = r["Measure"] as JObject;
                string measureStatus = (string)r["MeasureStatus"];
                string meas = measureStatus != null && measureStatus != "Success" ? measureStatus + " (유효 통계 제외)" : m == null ? "" : $"{m["MeasureIterations"] ?? m["Iterations"]}회 avg {((double)m["AvgMs"]):F3}ms med {((double)m["MedianMs"]):F3}ms p95 {((double)m["P95Ms"]):F3}ms alloc {(m["AllocationSupported"] != null && (bool)m["AllocationSupported"] ? (m["AllocBytesPerOp"] ?? m["TotalAllocatedBytesPerLoad"]).ToString() : "미지원")} gc {m["Gen0"]}/{m["Gen1"]}/{m["Gen2"]}";
                sb.AppendLine($"| {r["Case"]} | {r["Path"]} | {r["Status"]} | {((string)r["Detail"])?.Replace("|", "\\|").Replace("\n", " ")} | {meas} |");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    static string Listing(string root, out int count)
    {
        var sb = new StringBuilder(); count = 0;
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        { var i = new FileInfo(f); sb.Append(f.Substring(root.Length)).Append('|').Append(i.Length).Append('|').Append(i.LastWriteTimeUtc.Ticks).Append('\n'); count++; }
        return sb.ToString();
    }

    static void Log(string line)
    {
        log.AppendLine(line);
        if (logPath != null) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    static JObject FileHashes(Dictionary<string, string> hashes) { var o = new JObject(); foreach (var kv in hashes) o[kv.Key] = kv.Value; return o; }

    static string Short(string h) => h == null ? "null" : h.Substring(0, Math.Min(12, h.Length));

    static Dictionary<string, string> Args()
    {
        var a = Environment.GetCommandLineArgs();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < a.Length - 1; i++) if (a[i].StartsWith("-sme7", StringComparison.OrdinalIgnoreCase)) map[a[i].Substring(5)] = a[i + 1];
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

    static string Sha256Text(string s) { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").ToLowerInvariant(); }
}
