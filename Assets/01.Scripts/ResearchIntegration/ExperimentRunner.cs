using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>Editor 배치, Standalone CLI, UI가 함께 쓰는 선택 옵션. 잘못된 값은 ArgumentException — 0개 계획의 성공은 허용하지 않는다.</summary>
    public sealed class ExperimentOptions
    {
        public string Mode = "VerifyAndMeasure", Profile = "Smoke", DataRoot, ReportRoot, ResumeRun;
        public HashSet<string> Studies = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "B", "C" };
        public HashSet<string> Scales = new HashSet<string>(StringComparer.OrdinalIgnoreCase), Complexities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Shapes = new HashSet<string>(StringComparer.OrdinalIgnoreCase), Engines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Strategies = new HashSet<string>(StringComparer.OrdinalIgnoreCase), Cases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int BudgetSeconds = 180, Seed = 42;
        public int? WarmupOverride, IterationsOverride, DepthOverride, TurnsOverride, CommandsOverride;
        public string Distribution = "FixedV1", DataVersion = "V2";
        public bool Regression; public string BuildRoot;

        public static readonly string[] ValidModes = { "Verify", "Measure", "VerifyAndMeasure", "Both" };
        public static readonly string[] ValidProfiles = { "Smoke", "Quick", "Coverage", "Research" };

        /// <summary>-sme8Xxx value 형태 인자를 읽는다. 알 수 없는 -sme8 인자는 오류로 처리한다.</summary>
        public static ExperimentOptions Parse(string[] args, out string exitMode)
        {
            var o = new ExperimentOptions(); exitMode = "Play";
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "-sme8Mode", "-sme8Profile", "-sme8DataRoot", "-sme8ReportRoot", "-sme8Studies", "-sme8BudgetSeconds", "-sme8Scales", "-sme8Complexities", "-sme8Shapes", "-sme8Engines", "-sme8Strategies", "-sme8Cases", "-sme8ResumeRun", "-sme8Seed", "-sme8Distribution", "-sme8Regression", "-sme8BuildRoot", "-sme8DataVersion", "-sme8Warmup", "-sme8Iterations", "-sme8Depth", "-sme8Turns", "-sme8CommandsPerTurn" };
            int Number(string value, int min, string key) { if (!int.TryParse(value, NumberStyles.None,CultureInfo.InvariantCulture,out int n)||n<min)throw new ArgumentException(key+" invalid");return n; }
            string Val(int i) { if (i + 1 >= args.Length) throw new ArgumentException(args[i] + " 값이 없음"); return args[i + 1]; }
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("-sme8", StringComparison.OrdinalIgnoreCase)) continue;
                if (!known.Contains(args[i])) throw new ArgumentException("알 수 없는 인자: " + args[i]);
                string v = Val(i);
                switch (args[i].ToLowerInvariant())
                {
                    case "-sme8mode": exitMode = v; if (v != "Play" && v != "UiSmoke") { if (!ValidModes.Contains(v)) throw new ArgumentException("-sme8Mode는 Play|Verify|Measure|VerifyAndMeasure"); o.Mode = v == "Both" ? "VerifyAndMeasure" : v; } break;
                    case "-sme8profile": if (!ValidProfiles.Contains(v)) throw new ArgumentException("-sme8Profile은 " + string.Join("|", ValidProfiles)); o.Profile = v; break;
                    case "-sme8dataversion": if (v != "V1" && v != "V2" && v != "Both") throw new ArgumentException("V1|V2|Both"); o.DataVersion = v; break;
                    case "-sme8dataroot": o.DataRoot = v; break;
                    case "-sme8reportroot": o.ReportRoot = v; break;
                    case "-sme8studies": o.Studies = Set(v); foreach (var s in o.Studies) if (s != "A" && s != "B" && s != "C") throw new ArgumentException("-sme8Studies는 A,B,C"); break;
                    case "-sme8warmup": o.WarmupOverride=Number(v,0,args[i]);break;
                    case "-sme8iterations": o.IterationsOverride=Number(v,1,args[i]);break;
                    case "-sme8depth": o.DepthOverride=Number(v,1,args[i]);break;
                    case "-sme8turns": o.TurnsOverride=Number(v,1,args[i]);break;
                    case "-sme8commandsperturn": o.CommandsOverride=Number(v,1,args[i]);break;
                    case "-sme8budgetseconds": if (!int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out o.BudgetSeconds) || o.BudgetSeconds <= 0) throw new ArgumentException("-sme8BudgetSeconds는 양의 정수"); break;
                    case "-sme8scales": o.Scales = Set(v); break;
                    case "-sme8complexities": o.Complexities = Set(v); break;
                    case "-sme8shapes": o.Shapes = Set(v); break;
                    case "-sme8engines": o.Engines = Set(v); break;
                    case "-sme8strategies": o.Strategies = Set(v); break;
                    case "-sme8cases": o.Cases = Set(v); break;
                    case "-sme8resumerun": o.ResumeRun = v; break;
                    case "-sme8seed": if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out o.Seed)) throw new ArgumentException("-sme8Seed는 정수"); break;
                    case "-sme8distribution": o.Distribution = v; break;
                    case "-sme8regression": o.Regression = v == "true"; break;
                    case "-sme8buildroot": o.BuildRoot = v; break;
                }
                i++;
            }
            return o;
        }

        static HashSet<string> Set(string v) => new HashSet<string>(v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    public static class ExperimentPlanner
    {
        static readonly (string e, string s)[] ASmoke = { ("SQLiteNative", "Relational"), ("SQLiteORM", "Relational"), ("LiteDB", "Document") };
        static readonly (string e, string s)[] CSmoke = { ("Collection", "Canonical"), ("SQLiteNative", "Relational"), ("LiteDB", "Document") };
        static readonly (string e, string s)[] RuntimeSmoke = { ("Collection", "Canonical"), ("OptimizedCollection", "Canonical"), ("SQLiteNative", "Relational"), ("LiteDB", "Document") };

        public static ExperimentPlan Build(ExperimentOptions o)
        {
            var plan = new ExperimentPlan { RunId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6), Profile = o.Profile, Mode = o.Mode, DataRoot = o.DataRoot, BudgetSeconds = o.BudgetSeconds };
            foreach (var sc in o.Scales) if (!Enum.TryParse<DataScale>(sc, true, out _) ) throw new ArgumentException("알 수 없는 Scale: " + sc);
            foreach (var cx in o.Complexities) if (!Enum.TryParse<DataComplexity>(cx, true, out _)) throw new ArgumentException("알 수 없는 Complexity: " + cx);
            foreach (var sh in o.Shapes) if (!Enum.TryParse<DataShape>(sh, true, out _) && !sh.Equals("Canonical", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("알 수 없는 Shape: " + sh);
            var knownEngines = new HashSet<string>(EngineCatalog.RuntimePaths().Select(p => p.Engine), StringComparer.OrdinalIgnoreCase);
            knownEngines.Add("RocksDB");
            foreach (var e in o.Engines) if (!knownEngines.Contains(e.Split('/')[0])) throw new ArgumentException("알 수 없는 엔진: " + e);
            foreach (var st in o.Strategies) if (!StrategyNames.Contains(st, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("알 수 없는 전략: " + st);

            var scales = o.Scales.Count > 0 ? o.Scales.ToList() : ((o.Profile == "Quick" || o.Profile == "Research") ? new List<string> { "S100", "S1K" } : new List<string> { "S100" });
            var cxs = o.Complexities.Count > 0 ? o.Complexities.ToList() : (o.Profile == "Coverage" ? new List<string> { "C1_Low", "C2_Mid", "C3_High" } : new List<string> { "C3_High" });
            bool quick = o.Profile != "Smoke";
            foreach (var scale in scales) foreach (var cx in cxs)
            {
                if (o.Studies.Contains("A") && o.DataVersion != "V1") AddA(plan, o, scale, cx, quick);
                if (o.Studies.Contains("A") && o.DataVersion != "V2")
                    foreach (string eng in new[] { "SQLiteNative", "SQLiteORM", "LiteDB", "RocksDB" }) foreach (string sh in new[] { "Relational", "Document", "Sparse" }) foreach (string cs in new[] { "V1-A", "V1-B", "V1-C", "V1-D", "V1-Bulk" })
                        if (Pass(o, eng, sh, cs)) plan.Rows.Add(Row(o, "A", cs, eng, sh, scale, cx, 1, 2, version: "V1"));
                if (o.DataVersion != "V1" && o.Studies.Contains("B")) AddB(plan, o, scale, cx, quick);
                if (o.DataVersion != "V1" && o.Studies.Contains("C")) AddC(plan, o, scale, cx, quick);
            }
            foreach (var r in plan.Rows)
            {
                if(r.DataVersion!="Fixture") { r.Warmup=o.WarmupOverride??r.Warmup; r.Iterations=o.IterationsOverride??r.Iterations; }
                if(r.Depth>0)r.Depth=o.DepthOverride??r.Depth;
                if(r.Turns>0)r.Turns=o.TurnsOverride??r.Turns;
                if(r.CommandsPerTurn>0)r.CommandsPerTurn=o.CommandsOverride??r.CommandsPerTurn;
                r.Seal();
            }
            var dupes = plan.Rows.GroupBy(r => r.CombinationId).Where(g => g.Count() > 1).ToList();
            if (dupes.Count > 0) throw new InvalidOperationException("중복 CombinationId: " + dupes[0].Key);
            if (plan.Rows.Count == 0) throw new ArgumentException("선택한 필터에 해당하는 계획 행이 0개");
            return plan.Seal();
        }

        public static readonly string[] StrategyNames = { "CSharpDeepCopy", "CSharpCommand", "CSharpDelta", "SQLiteSnapshot", "SQLiteChangeLog", "LiteDbHistory", "SQLiteSavepoint", "LiteDbTransaction", "CSharpJournal", "StateOnly", "NativeBackup" };

        static bool Pass(ExperimentOptions o, string engine, string shape, string cs, string strategy = "")
        {
            if (o.Engines.Count > 0 && !o.Engines.Contains(engine) && !o.Engines.Contains(engine + "/" + shape)) return false;
            if (o.Shapes.Count > 0 && !o.Shapes.Contains(shape)) return false;
            if (o.Cases.Count > 0 && !o.Cases.Contains(cs)) return false;
            if (o.Strategies.Count > 0 && strategy.Length > 0 && !o.Strategies.Contains(strategy) && !o.Strategies.Contains(strategy.Replace("WithHistory:", ""))) return false;
            return true;
        }

        static PlanRow Row(ExperimentOptions o, string study, string cs, string engine, string shape, string scale, string cx, int warm, int iter, string strategy = "", string version = "V2") =>
            new PlanRow { Study = study, Case = cs, Engine = engine, Shape = shape, Strategy = strategy, Scale = scale, Complexity = cx, Distribution = o.Distribution, Seed = o.Seed, Mode = o.Mode, Profile = o.Profile, Warmup = warm, Iterations = iter, DataVersion = version };

        static void AddA(ExperimentPlan plan, ExperimentOptions o, string scale, string cx, bool quick)
        {
            var paths = (o.Profile == "Coverage" || o.Profile == "Research") ? MasterPaths() : ASmoke;
            var cases = o.Profile == "Smoke" ? new[] { "A-01", "A-02", "A-07", "A-08", "A-09" } : new[] { "A-01", "A-02", "A-03", "A-04", "A-05", "A-06", "A-07", "A-08", "A-09" };
            foreach (var (e, s) in paths)
            {
                foreach (var c in cases) if (Pass(o, e, s, c)) plan.Rows.Add(c == "A-01" ? Row(o, "A", c, e, s, scale, cx, 1, 3) : Row(o, "A", c, e, s, scale, cx, 2, 8));
                if (Pass(o, e, s, "A-10") && scale == "S100") plan.Rows.Add(Row(o, "A", "A-10", e, s, scale, cx, 0, 0, version: "Fixture"));
            }
        }

        static (string, string)[] MasterPaths() => new[] { "SQLiteNative", "SQLiteORM", "LiteDB" }.SelectMany(e => new[] { "Relational", "Document", "Sparse" }.Select(s => (e, s))).ToArray();

        static void AddB(ExperimentPlan plan, ExperimentOptions o, string scale, string cx, bool quick)
        {
            var paths = (o.Profile == "Coverage" || o.Profile == "Research") ? EngineCatalog.RuntimePaths().ToArray() : RuntimeSmoke;
            string[] hot = o.Profile == "Smoke" ? new[] { "H02", "H03", "H09" } : HotOpsAll;
            string[] cold = o.Profile == "Smoke" ? new[] { "C03", "C04" } : ColdOpsAll;
            foreach (var (e, s) in paths)
            {
                foreach (var h in hot) if (Pass(o, e, s, h)) plan.Rows.Add(Row(o, "B", h, e, s, scale, cx, 16, 32));
                foreach (var c in cold) if (Pass(o, e, s, c)) plan.Rows.Add(Row(o, "B", c, e, s, scale, cx, 1, 3));
                if (Pass(o, e, s, "Mixed")) { var r = Row(o, "B", "Mixed", e, s, scale, cx, 2, 8); r.CommandsPerTurn = 20; plan.Rows.Add(r); }
            }
        }

        static readonly string[] HotOpsAll = Enumerable.Range(1, 10).Select(i => "H" + i.ToString("D2")).ToArray();
        static readonly string[] ColdOpsAll = Enumerable.Range(1, 10).Select(i => "C" + i.ToString("D2")).ToArray();

        static void AddC(ExperimentPlan plan, ExperimentOptions o, string scale, string cx, bool quick)
        {
            var paths = (o.Profile == "Coverage" || o.Profile == "Research") ? EngineCatalog.RuntimePaths().ToArray() : CSmoke;
            foreach (var (e, s) in paths)
            {
                foreach (var c in CExperiment.UncommittedCases) if (Pass(o, e, s, c, CExperiment.TxName(e))) plan.Rows.Add(Row(o, "C", c, e, s, scale, cx, 0, CIter(o), CExperiment.TxName(e)));
                foreach (var h in StrategyCatalogHistory())
                {
                    if (!CExperiment.StrategySupports(h, e, s)) continue;
                    if (Pass(o, e, s, CExperiment.History, h)) { var r = Row(o, "C", CExperiment.History, e, s, scale, cx, CWarm(o), CIter(o), h); r.Depth = 2; r.Turns = 3; r.CommandsPerTurn = 4; plan.Rows.Add(r); }
                    if (Pass(o, e, s, CExperiment.SaveLoad, h)) { var r = Row(o, "C", CExperiment.SaveLoad, e, s, scale, cx, CWarm(o), CIter(o), "WithHistory:" + h); r.Depth = 2; r.Turns = 3; r.CommandsPerTurn = 4; plan.Rows.Add(r); }
                }
                if (Pass(o, e, s, CExperiment.SaveLoad, "StateOnly")) { var r = Row(o, "C", CExperiment.SaveLoad, e, s, scale, cx, CWarm(o), CIter(o), "StateOnly"); r.Turns = 3; r.CommandsPerTurn = 4; plan.Rows.Add(r); }
                if (EngineCatalog.IsSqlite(e) && Pass(o, e, s, CExperiment.SaveLoad, "NativeBackup")) { var r = Row(o, "C", CExperiment.SaveLoad, e, s, scale, cx, CWarm(o), CIter(o), "NativeBackup"); r.Turns = 3; r.CommandsPerTurn = 4; plan.Rows.Add(r); }
            }
        }

        static int CWarm(ExperimentOptions o) => o.Profile == "Smoke" ? 0 : 1;
        static int CIter(ExperimentOptions o) => o.Profile == "Smoke" ? 2 : 3;

        static string[] StrategyCatalogHistory() => SQLiteMemoryEngine.ResearchC.StrategyCatalog.History;
    }

    /// <summary>순차 실행기. 예산/취소는 조합 경계와 각 실험의 반복·틱 경계에서 확인한다. 조합마다 attempt 파일을 staging에서 완성한 뒤 이동한다.</summary>
    public sealed class ExperimentRunner
    {
        public readonly ExperimentPlan Plan; public readonly ExperimentOptions Options; public readonly RunEnvironment Env;
        public readonly List<AttemptResult> Attempts = new List<AttemptResult>();
        public Action<RunProgress> Progress = _ => { };
        public string RunDir { get; private set; }
        volatile bool cancel;
        readonly StringBuilder log = new StringBuilder();
        readonly Stopwatch clock = Stopwatch.StartNew();
        public void Cancel() { cancel = true; }
        public string LogText => log.ToString();
        public Action<string> LogSink = _ => { };

        public ExperimentRunner(ExperimentPlan plan, ExperimentOptions options, RunEnvironment env) { Plan = plan; Options = options; Env = env; }

        void Log(string m) { string line = $"[{clock.Elapsed.TotalSeconds,7:F1}s] {m}"; log.AppendLine(line); LogSink(line); }

        /// <summary>출력 위치가 입력(DataRoot)·Assets와 겹치지 않는지 정규화된 절대 경로로 확인한다.</summary>
        public static string ValidateOutput(string reportRoot, string dataRoot)
        {
            if (string.IsNullOrWhiteSpace(reportRoot)) throw new ArgumentException("ReportRoot가 필요함");
            string r = Norm(reportRoot), d = Norm(dataRoot ?? "");
            if (d.Length > 0 && (r == d || r.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase) || d.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("ReportRoot가 DataRoot와 겹침");
            if (r.IndexOf("/Assets/", StringComparison.OrdinalIgnoreCase) >= 0 || r.EndsWith("/Assets", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("ReportRoot는 Assets 아래에 둘 수 없음");
            string probe = r; while (!Directory.Exists(probe) && probe.Contains("/")) probe = probe.Substring(0, probe.LastIndexOf('/'));
            if (Directory.Exists(probe) && (new DirectoryInfo(probe).Attributes & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("ReportRoot가 reparse point(링크) 위에 있음");
            return r;
        }

        static string Norm(string p) => Path.GetFullPath(p).Replace('\\', '/').TrimEnd('/');

        public int Run()
        {
            string root = ValidateOutput(Options.ReportRoot, Options.DataRoot);
            RunDir = Path.Combine(root, Plan.RunId);
            if (Directory.Exists(RunDir)) throw new IOException("기존 RunId 디렉터리를 재사용/덮어쓰지 않음: " + RunDir);
            Directory.CreateDirectory(RunDir);
            ExperimentWriter.AtomicWrite(Path.Combine(RunDir, "run-plan.json"), new JObject
            {
                ["RunId"] = Plan.RunId, ["PlanHash"] = Plan.PlanHash, ["Profile"] = Plan.Profile, ["Mode"] = Plan.Mode, ["EnvId"] = Env.EnvId, ["BudgetSeconds"] = Plan.BudgetSeconds, ["DataRoot"] = Path.GetFullPath(Options.DataRoot),
                ["Rows"] = new JArray(Plan.Rows.Select(r => (JToken)new JObject { ["CombinationId"] = r.CombinationId, ["Key"] = r.Key() })),
            }.ToString(Formatting.Indented));

            var data = new ExperimentData(Options.DataRoot, Path.Combine(Path.GetTempPath(), "sme8-" + Plan.RunId), Options.Seed);
            var cx = new RunContext { Data = data, CancelRequested = () => cancel, OverBudget = () => clock.Elapsed.TotalSeconds > Plan.BudgetSeconds, Log = Log };
            var prior = Options.ResumeRun == null ? null : PriorRun.Load(Options.ResumeRun, Plan, Env, Log);
            Log($"[Run] {Plan.RunId} PlanHash {Plan.PlanHash.Substring(0, 12)} 조합 {Plan.Rows.Count}, 예산 {Plan.BudgetSeconds}s, 환경 {Env.BuildKind}/{Env.EnvId}");
            int done = 0;
            foreach (var row in Plan.Rows)
            {
                var a = new AttemptResult { Row = row, AttemptId = "A" + Guid.NewGuid().ToString("N").Substring(0, 10), StartUtc = DateTime.UtcNow };
                cx.OnPhase = ph => { a.Phase = ph; Progress(new RunProgress { Study = row.Study, Combination = row.Path, Phase = ph, Done = done, Total = Plan.Rows.Count, ElapsedSeconds = clock.Elapsed.TotalSeconds }); };
                var reused = prior?.TryReuse(row, a);
                if (reused == true) { Log($"  [REUSE] {row.Path}: 이전 증적 재사용 ({a.Status}, 표본 {a.Samples.Count})"); }
                else if (cancel) { a.Status = ExpStatus.Cancelled; a.Reason = "사용자 취소 — 시작 전"; a.Phase = ExpPhase.Planned; }
                else if (cx.OverBudget()) { a.Status = ExpStatus.NotStarted; a.Reason = "시간 예산 초과 — 조합 경계에서 시작하지 않음"; }
                else
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        a.Phase = ExpPhase.Preparing; cx.OnPhase(a.Phase);
                        switch (row.Study)
                        {
                            case "A": if (row.DataVersion == "V1") V1Experiment.Run(row, cx, a); else AExperiment.Run(row, cx, a); break;
                            case "B": BExperiment.RunRow(row, cx, a); break;
                            default: CExperiment.RunRow(row, cx, a); break;
                        }
                    }
                    catch (MissingInputException ex) { a.Status = ExpStatus.Missing; a.Reason = ex.Message; }
                    catch (OperationCanceledException) { a.Status = cancel ? ExpStatus.Cancelled : ExpStatus.Timeout; a.Reason = "중단"; }
                    catch (Exception ex) { a.Status = ExpStatus.Fail; a.Reason = ex.GetType().Name + ": " + ex.Message; a.Verified = a.Verified ?? false; }
                    a.ElapsedMs = sw.Elapsed.TotalMilliseconds;
                    if (a.Status == ExpStatus.Pass && (a.Verified != true || a.Samples.Any(s => !s.Valid))) a.Status = ExpStatus.Fail;
                    if (a.Status != ExpStatus.Pass)
                    {
                        a.Measured = false;
                        foreach (var sample in a.Samples) { sample.Valid = false; if (string.IsNullOrEmpty(sample.FailureReason)) sample.FailureReason = a.Reason; }
                    }
                    a.Phase = ExpPhase.Done;
                }
                a.EndUtc = DateTime.UtcNow;
                for (int i = 0; i < a.Samples.Count; i++) if (a.Samples[i].SampleId == null) { a.Samples[i].SampleId = ExperimentWriter.SampleIdOf(a.AttemptId, i); a.Samples[i].CombinationId = row.CombinationId; a.Samples[i].AttemptId = a.AttemptId; }
                Attempts.Add(a); done++;
                StageAttempt(a);
                Log($"  [{a.Status,-11}] {row.Path} — {(a.Reason.Length > 0 ? a.Reason : "OK")} (표본 {a.ValidSamples}/{a.Samples.Count}, {a.ElapsedMs:F0}ms)");
                Progress(new RunProgress { Study = row.Study, Combination = row.Path, Phase = ExpPhase.Done, Done = done, Total = Plan.Rows.Count, ElapsedSeconds = clock.Elapsed.TotalSeconds });
            }
            var extra = new JObject { ["ElapsedSeconds"] = clock.Elapsed.TotalSeconds, ["ResumedFrom"] = Options.ResumeRun, ["Reused"] = Attempts.Count(x => x.Reused), ["Scratch"] = data.Scratch };
            ExperimentWriter.WriteAll(RunDir, Plan, Attempts, Env, extra, LogText);
            try { if (Directory.Exists(data.Scratch)) Directory.Delete(data.Scratch, true); } catch (Exception ex) { Log("scratch 정리 실패: " + ex.Message); }
            return ExitCode(ExperimentWriter.SelectAttempts(Attempts));
        }

        /// <summary>0=통과, 1=실패, 3=Timeout/NotStarted/Missing/Cancelled. (2=입력/예외 오류는 호출자가 처리)</summary>
        public static int ExitCode(IEnumerable<AttemptResult> selected)
        {
            var list = selected.ToList();
            if (list.Any(a => a.Status == ExpStatus.Fail)) return 1;
            if (list.Any(a => a.Status == ExpStatus.Timeout || a.Status == ExpStatus.NotStarted || a.Status == ExpStatus.Missing || a.Status == ExpStatus.Cancelled)) return 3;
            return 0;
        }

        void StageAttempt(AttemptResult a)
        {
            string finalDir = Path.Combine(RunDir, "attempts", a.Row.CombinationId, a.AttemptId);
            string staging = Path.Combine(RunDir, ".staging-" + a.AttemptId);
            Directory.CreateDirectory(staging);
            string samplePath = Path.Combine(staging, "samples.csv");
            File.WriteAllText(samplePath, ExperimentWriter.SamplesCsv(Plan.RunId, new[] { a }), new UTF8Encoding(false));
            var evidence = ExperimentWriter.AttemptJson(a, Plan.RunId);
            evidence["SamplesSha256"] = Hashing.Sha256File(samplePath);
            File.WriteAllText(Path.Combine(staging, "attempt.json"), evidence.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(staging, "attempt.sha256"), Hashing.Sha256File(Path.Combine(staging, "attempt.json")));
            Directory.CreateDirectory(Path.GetDirectoryName(finalDir));
            // Windows file scanners can briefly hold newly written files. Publish only the complete sealed attempt.
            for (int retry = 0; retry < 4; retry++)
            {
                try { Directory.Move(staging, finalDir); return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && !Directory.Exists(finalDir) && Directory.Exists(staging))
                { Thread.Sleep(25 * (retry + 1)); }
            }
            if (Directory.Exists(finalDir)) throw new IOException("시도 출력 충돌: " + finalDir);
            Directory.CreateDirectory(finalDir);
            // The seal is published last, so resume rejects any interrupted fallback publication.
            foreach (var name in new[] { "samples.csv", "attempt.json", "attempt.sha256" })
                ExperimentWriter.AtomicWrite(Path.Combine(finalDir, name), File.ReadAllText(Path.Combine(staging, name)));
            try { Directory.Delete(staging, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>이전 Run의 완료 증적. 계획 키·EnvId·입력 파일 SHA-256·표본 파일 해시/건수가 모두 일치할 때만 재사용한다.</summary>
    public sealed class PriorRun
    {
        readonly Dictionary<string, JObject> byKey = new Dictionary<string, JObject>(); Action<string> log;

        public static PriorRun Load(string runDir, ExperimentPlan current, RunEnvironment env, Action<string> log)
        {
            string planPath = Path.Combine(runDir, "run-plan.json");
            if (!File.Exists(planPath)) throw new ArgumentException("재개 대상에 run-plan.json 없음: " + runDir);
            var p = JObject.Parse(File.ReadAllText(planPath));
            var pr = new PriorRun { log = log };
            if ((string)p["EnvId"] != env.EnvId || (string)p["PlanHash"] != current.PlanHash || !string.Equals((string)p["DataRoot"], Path.GetFullPath(current.DataRoot), StringComparison.OrdinalIgnoreCase)) { log("[Resume] 환경/코드 식별자 불일치 — 이전 증적을 재사용하지 않음"); return pr; }
            string attempts = Path.Combine(runDir, "attempts");
            if (Directory.Exists(attempts))
                foreach (var f in Directory.GetFiles(attempts, "attempt.json", SearchOption.AllDirectories))
                {
                    try {
                        var dir = Path.GetDirectoryName(f);
                        var seal = Path.Combine(dir, "attempt.sha256");
                        if (!File.Exists(seal) || File.ReadAllText(seal).Trim() != Hashing.Sha256File(f)) continue;
                        var j = JObject.Parse(File.ReadAllText(f)); j["__dir"] = dir; pr.byKey[(string)j["Key"]] = j;
                    } catch { /* 손상 파일은 무시 → 재실행 */ }
                }
            return pr;
        }

        public bool TryReuse(PlanRow row, AttemptResult a)
        {
            if (!byKey.TryGetValue(row.Key(), out var j)) return false;
            string status = (string)j["Status"];
            if (status != "Pass" && status != "Unsupported") return false;   // 실패·취소·미시작은 다시 실행한다.
            foreach (var ev in j["Evidence"].Select(x => (string)x).Where(x => x.Contains(" sha256=") && !x.StartsWith("save:")))
            {
                int k = ev.LastIndexOf(" sha256=", StringComparison.Ordinal); string path = ev.Substring(0, k), sha = ev.Substring(k + 8);
                if (!File.Exists(path) || Hashing.Sha256File(path) != sha) { log("[Resume] 입력 파일 변경 감지 — 재실행: " + row.Path); return false; }
            }
            string dir = (string)j["__dir"]; string samplesPath = Path.Combine(dir, "samples.csv");
            if (!File.Exists(samplesPath) || (string)j["SamplesSha256"] != Hashing.Sha256File(samplesPath)) return false;
            if (status == "Pass" && (bool?)j["Verified"] != true) return false;
            var parsed = Csv.Parse(File.ReadAllText(samplesPath)).ToList();
            if (parsed.Count == 0 || !parsed[0].SequenceEqual(ExperimentWriter.SampleHeader) || parsed.Skip(1).Any(r => r.Length != ExperimentWriter.SampleHeader.Length)) return false;
            var rows = parsed.Skip(1).ToList();
            if (rows.Count != (int)j["SampleCount"]) { log("[Resume] 표본 건수 불일치 — 재실행: " + row.Path); return false; }
            a.AttemptId = (string)j["AttemptId"]; a.Status = (ExpStatus)Enum.Parse(typeof(ExpStatus), status); a.Reason = (string)j["Reason"] ?? "";
            a.Verified = (bool?)j["Verified"]; a.Measured = (bool)j["Measured"]; a.InputHash = (string)j["InputHash"]; a.InitialHash = (string)j["InitialHash"]; a.FinalHash = (string)j["FinalHash"];
            a.ExpectedHash = (string)j["ExpectedHash"]; a.TraceHash = (string)j["TraceHash"]; a.GcGen0 = (int)j["Gen0"]; a.GcGen1 = (int)j["Gen1"]; a.GcGen2 = (int)j["Gen2"];
            a.AllocationSupported = (bool)j["AllocationSupported"]; a.AllocationNote = (string)j["AllocationNote"]; a.ElapsedMs = (double)j["ElapsedMs"];
            a.Phase = ExpPhase.Done; a.Reused = true;
            foreach (var e in j["Evidence"]) a.Evidence.Add((string)e);
            foreach (JProperty m in ((JObject)j["Metrics"]).Properties()) a.Metrics[m.Name] = m.Value.ToObject<object>();
            foreach (var r in rows)
                a.Samples.Add(new Sample
                {
                    SampleId = r[3], CombinationId = r[1], AttemptId = r[2], Index = int.Parse(r[4], CultureInfo.InvariantCulture), Step = r[5], Section = r[6], Valid = r[7] == "true", FailureReason = r[8].Length == 0 ? null : r[8],
                    Ticks = long.Parse(r[9], CultureInfo.InvariantCulture), Frequency = long.Parse(r[10], CultureInfo.InvariantCulture), Ms = double.Parse(r[11], CultureInfo.InvariantCulture),
                    Ops = r[12].Length == 0 ? (long?)null : long.Parse(r[12], CultureInfo.InvariantCulture), Rows = r[13].Length == 0 ? (long?)null : long.Parse(r[13], CultureInfo.InvariantCulture),
                    AllocBytes = r[14].Length == 0 ? (long?)null : long.Parse(r[14], CultureInfo.InvariantCulture),
                });
            return true;
        }
    }
}
