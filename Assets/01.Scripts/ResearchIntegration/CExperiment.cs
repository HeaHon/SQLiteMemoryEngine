using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchC;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>
    /// 연구 C 정식 측정 (Phase 6의 NotStarted를 대체). 실제 StrategyCatalog/HistoryRunner/GameSave를 호출하고
    /// 구간(Section)별로 시간을 잰다. ExportState·해시·Oracle 대조는 모두 타이머 밖이다.
    /// 미커밋: C-R01~R07 (퀘스트 보상 포함). 이력: C-History. 저장: C-SaveLoad.
    /// </summary>
    public static class CExperiment
    {
        public static readonly string[] UncommittedCases = { "C-R01", "C-R02", "C-R03", "C-R04", "C-R05", "C-R06", "C-R07" };
        public const string History = "C-History", SaveLoad = "C-SaveLoad";

        public static string TxName(string engine) => EngineCatalog.IsSqlite(engine) ? "SQLiteSavepoint" : engine == "LiteDB" ? "LiteDbTransaction" : "CSharpJournal";

        public static bool StrategySupports(string strategy, string engine, string shape) =>
            strategy.StartsWith("CSharp", StringComparison.Ordinal) ? EngineCatalog.IsCanonical(engine) :
            strategy == "LiteDbHistory" ? engine == "LiteDB" : EngineCatalog.IsSqlite(engine);

        public static AttemptResult RunRow(PlanRow row, RunContext cx, AttemptResult res)
        {
            var scale = (DataScale)Enum.Parse(typeof(DataScale), row.Scale); var complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity), row.Complexity);
            var dist = (DistributionProfile)Enum.Parse(typeof(DistributionProfile), row.Distribution);
            res.Phase = ExpPhase.ValidatingInput; cx.OnPhase(res.Phase);
            bool canonical = EngineCatalog.IsCanonical(row.Engine);
            var stores = canonical ? new (V2StorageFormat, DataShape)[0] : new[] { EngineCatalog.StoreOf(row.Engine, row.Shape) };
            DataSetContext ds;
            try { ds = cx.Data.Open(scale, complexity, dist, stores); }
            catch (MissingInputException ex) { res.Status = ExpStatus.Missing; res.Reason = ex.Message; return res; }
            if (row.Strategy.Length > 0 && row.Case == History && !StrategySupports(row.Strategy, row.Engine, row.Shape))
            { res.Status = ExpStatus.Unsupported; res.Reason = $"{row.Strategy}은(는) {row.Engine}/{row.Shape}를 지원하지 않음"; return res; }

            cx.Data.PrepareFixture(ds, stores);
            res.InputHash = ds.InitialHash; res.Metrics["FixtureHash"] = ds.FixtureHash; res.Metrics["DatasetId"] = ds.DatasetId; res.Metrics["DataVersion"] = "V2+CFixture";
            foreach (var kv in ds.ShaBefore) res.Evidence.Add(kv.Key + " sha256=" + kv.Value);
            bool alloc = AllocProbe.Supported(out string note); res.AllocationSupported = alloc; res.AllocationNote = note;
            try
            {
                if (row.Case == History) RunHistory(row, cx, res, ds);
                else if (row.Case == SaveLoad) RunSave(row, cx, res, ds);
                else if (row.Case == "C-R07") RunQuest(row, cx, res, ds);
                else RunUncommitted(row, cx, res, ds);
            }
            catch (Exception ex) { res.Status = ExpStatus.Fail; res.Reason = ex.GetType().Name + ": " + ex.Message; res.Verified = false; }
            if (ds.ChangedInputs().Any()) { res.Status = ExpStatus.Fail; res.Reason = "입력 파일 변경 감지"; }
            return res;
        }

        static HotPathSession NewSession(DataSetContext ds, string engine, string shape) => EngineCatalog.Create(engine, shape, ds.Fixture, ds.FixturePathOf);

        static void Add(AttemptResult res, string section, long ticks, int index, bool valid = true, string why = null, long? ops = null)
        {
            var s = Sample.FromTicks(ticks, Stopwatch.Frequency, index); s.Section = section; s.Valid = valid; s.FailureReason = why; s.Ops = ops; res.Samples.Add(s);
        }

        static void Finish(AttemptResult res, bool ok, string problem)
        {
            res.Verified = ok; res.Measured = res.Samples.Any(s => s.Valid && s.Step == "Measured");
            res.Status = ok ? ExpStatus.Pass : ExpStatus.Fail; res.Reason = ok ? "" : problem;
            if (!ok) foreach (var s in res.Samples) { s.Valid = false; s.FailureReason = problem; }
        }

        // ---------------- 미커밋 (C-R01~R06) ----------------

        static void RunUncommitted(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds)
        {
            var sc = CScenarios.Build(ds.Fixture, ds.FixtureKeys).FirstOrDefault(x => x.Id == row.Case);
            if (sc == null || (int)ds.Complexity < (int)sc.MinComplexity) { res.Status = ExpStatus.Unsupported; res.Reason = $"{row.Case}는 {ds.Complexity}에서 지원하지 않음"; return; }
            res.Strategy(TxName(row.Engine));
            int reps = row.Measure ? Math.Max(1, row.Iterations) : 1;
            using (var s = NewSession(ds, row.Engine, row.Shape))
            {
                var r = new HotResult(); string h0 = cx.Data.HashOf(s, out int i0); res.InitialHash = h0; res.ExpectedHash = h0;
                string pre = Probe.Signature(s, sc.Probes);
                var sql = s as SqliteSessionBase;
                for (int rep = -row.Warmup; rep < reps; rep++)
                {
                    if (cx.Stop(out var why)) { res.Status = why; res.Reason = "반복 경계에서 중단"; return; }
                    bool warm = rep < 0; int index = Math.Max(0, rep);
                    long t0 = Stopwatch.GetTimestamp();
                    s.BeginTick(); string point = sql?.SavepointBegin();
                    foreach (var c in sc.Mutations) TraceRunner.Run(s, c, r);
                    WorldTurn.Advance(s);
                    long t1 = Stopwatch.GetTimestamp();
                    string mid = Probe.Signature(s, sc.Probes);         // 열린 틱의 실제 중간 상태 관측 (측정 밖)
                    long t2 = Stopwatch.GetTimestamp();
                    if (point != null) { sql.SavepointRollbackTo(point); sql.SavepointRelease(point); }
                    s.RollbackTick();
                    long t3 = Stopwatch.GetTimestamp();
                    if (mid == pre) { Finish(res, false, "변경이 실제로 일어나지 않음(Probe 불변)"); return; }
                    string h = cx.Data.HashOf(s, out int iss);
                    if (h != h0 || iss != 0) { Finish(res, false, "롤백 뒤 해시 불일치"); return; }
                    if (warm || !row.Measure) continue;
                    Add(res, "Mutate", t1 - t0, index, ops: sc.Mutations.Length); Add(res, "Rollback", t3 - t2, index, ops: 1);
                }
                res.FinalHash = h0;
                // 같은 세션에서 정상 커밋 후 독립 기준과 비교 (타이머 밖)
                s.BeginTick(); foreach (var c in sc.Mutations) TraceRunner.Run(s, c, r); s.CommitTick();
                string after = cx.Data.HashOf(s, out int i2);
                string oracle; using (var o = new CollectionSession(ds.Fixture)) { var rr = new HotResult(); o.BeginTick(); foreach (var c in sc.Mutations) TraceRunner.Run(o, c, rr); o.CommitTick(); oracle = cx.Data.HashOf(o, out _); }
                res.Metrics["MutationCommands"] = sc.Mutations.Length; res.Metrics["CommitHash"] = after;
                Finish(res, after == oracle && i2 == 0, "롤백 뒤 같은 세션 성공 턴이 기준과 다름");
            }
        }

        static void RunQuest(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds)
        {
            if (ds.Complexity != DataComplexity.C3_High) { res.Status = ExpStatus.Unsupported; res.Reason = "C-R07 requires C3"; return; }
            var k = ds.FixtureKeys;
            int rewardCount = ds.Fixture.Master.QuestRewards.Count(q => q.QuestId == k.QuestId);
            if (rewardCount < 2) { Finish(res, false, "다중 보상 fixture 없음"); return; }
            var cmd = TraceCommand.FromCold(new ColdCommand { Op = ColdOp.C08, EntityId = k.QuestEntity, A = k.QuestId, B = k.QuestRequired });
            var fail = cmd; fail.Cold.FailAfter = 1;
            string input = ds.FixtureHash;
            string expected;
            using (var oracle = new CollectionSession(ds.Fixture))
            { oracle.BeginTick(); TraceRunner.Run(oracle, cmd, new HotResult()); oracle.CommitTick(); expected = cx.Data.HashOf(oracle, out _); }
            res.InitialHash = input; res.ExpectedHash = expected; res.TraceHash = TraceRunner.Hash(new[] { cmd, fail, cmd });
            for (int rep = -(row.Measure ? row.Warmup : 0); rep < (row.Measure ? row.Iterations : 1); rep++)
            {
                if (cx.Stop(out var why)) { res.Status = why; return; }
                using (var session = NewSession(ds, row.Engine, row.Shape))
                {
                    var result = new HotResult();
                    var sql = session as SqliteSessionBase;
                    session.BeginTick(); var point = sql?.SavepointBegin();
                    long t0 = Stopwatch.GetTimestamp(); TraceRunner.Run(session, cmd, result); long t1 = Stopwatch.GetTimestamp();
                    if (result.Status != ColdCode.Ok || result.V2 != rewardCount) { session.RollbackTick(); Finish(res, false, "보상 지급 불일치"); return; }
                    long r0 = Stopwatch.GetTimestamp();
                    if (point != null) { sql.SavepointRollbackTo(point); sql.SavepointRelease(point); }
                    session.RollbackTick(); long r1 = Stopwatch.GetTimestamp();
                    if (cx.Data.HashOf(session, out int issue) != input || issue != 0) { Finish(res, false, "보상 롤백 해시 불일치"); return; }
                    session.BeginTick(); point = sql?.SavepointBegin();
                    bool failed = false;
                    try { TraceRunner.Run(session, fail, result); } catch (ForcedFailureException) { failed = true; }
                    if (point != null) { sql.SavepointRollbackTo(point); sql.SavepointRelease(point); }
                    session.RollbackTick();
                    if (!failed || cx.Data.HashOf(session, out issue) != input || issue != 0) { Finish(res, false, "부분 보상 실패 복구 불일치"); return; }
                    session.BeginTick(); TraceRunner.Run(session, cmd, result); session.CommitTick();
                    res.FinalHash = cx.Data.HashOf(session, out issue);
                    if (res.FinalHash != expected || issue != 0) { Finish(res, false, "재시도 해시 불일치"); return; }
                    session.BeginTick(); TraceRunner.Run(session, cmd, result); session.RollbackTick();
                    if (result.Status != ColdCode.AlreadyRewarded) { Finish(res, false, "중복 보상 허용"); return; }
                    if (row.Measure && rep >= 0) { Add(res, "QuestReward", t1 - t0, rep, ops: rewardCount); Add(res, "Rollback", r1 - r0, rep); }
                }
            }
            Finish(res, true, null);
        }

        static void Strategy(this AttemptResult res, string name) => res.Metrics["RecoveryStrategy"] = name;

        // ---------------- 커밋 이력 ----------------

        sealed class Oracle { public List<string> Hash = new List<string>(); public List<List<int[]>> Results = new List<List<int[]>>(); public List<ulong> Prng = new List<ulong>(); }

        static Oracle RunOracle(DataSetContext ds, ExperimentData data, IReadOnlyList<CTurn> turns)
        {
            var o = new Oracle();
            using (var s = new CollectionSession(ds.Fixture))
            {
                o.Hash.Add(data.HashOf(s, out _)); var r = new HotResult();
                foreach (var t in turns)
                {
                    var res = new List<int[]>(); s.BeginTick();
                    foreach (var c in t.Commands) { TraceRunner.Run(s, c, r); var l = new List<int>(); r.AppendTo(l); res.Add(l.ToArray()); }
                    o.Prng.Add(WorldTurn.Advance(s)); s.CommitTick();
                    o.Hash.Add(data.HashOf(s, out int iss)); o.Results.Add(res);
                    if (iss != 0) throw new InvalidOperationException("기준 Collection 검증기 이슈");
                }
            }
            return o;
        }

        static void RunHistory(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds)
        {
            int depth = Math.Max(1, row.Depth), n = Math.Max(1, row.Turns);
            var turns = CScenarios.HistoryTurns(ds.Fixture, ds.FixtureKeys, n, Math.Max(1, row.CommandsPerTurn), 3);
            var oracle = RunOracle(ds, cx.Data, turns);
            var branchTurn = CScenarios.HistoryTurns(ds.Fixture, ds.FixtureKeys, n + 1, Math.Max(1, row.CommandsPerTurn), 9)[0];
            int back = Math.Min(Math.Min(2, depth), n);
            var branchOracle = RunOracle(ds, cx.Data, turns.Take(n - back).Concat(new[] { branchTurn }).ToList());
            res.ExpectedHash = branchOracle.Hash[n - back + 1]; res.InitialHash = oracle.Hash[0];
            int entities = ds.Fixture.Runtime.Entities.Count;
            var touched = new HashSet<int>(turns.SelectMany(t => t.Commands).Where(c => !c.IsCold ? c.Hot.EntityId != 0 : c.Cold.EntityId != 0).Select(c => c.IsCold ? c.Cold.EntityId : c.Hot.EntityId));
            res.Metrics["HistoryDepth"] = depth; res.Metrics["Turns"] = n; res.Metrics["CommandsPerTurn"] = row.CommandsPerTurn; res.Metrics["TotalCommands"] = turns.Sum(t => t.Commands.Length);
            res.Metrics["ChangedEntities"] = touched.Count; res.Metrics["EntityCount"] = entities; res.Metrics["ChangedEntityRate"] = (double)touched.Count / Math.Max(1, entities);
            res.Metrics["RecoveryStrategy"] = row.Strategy;

            int reps = row.Measure ? Math.Max(1, row.Iterations) : 1;
            for (int rep = -(row.Measure ? row.Warmup : 0); rep < reps; rep++)
            {
                if (cx.Stop(out var why)) { res.Status = why; res.Reason = "반복 경계에서 중단"; return; }
                bool record = row.Measure && rep >= 0; int idx = Math.Max(0, rep);
                bool full = true; // 모든 측정 반복에서 실제 복구 상태를 검증한다.
                var strategy = StrategyCatalog.Create(row.Strategy, Path.Combine(cx.Data.Scratch, "export"));
                string problem = null;
                using (var run = new HistoryRunner(strategy, NewSession(ds, row.Engine, row.Shape), depth))
                {
                    long t0 = Stopwatch.GetTimestamp(); run.Initialize(); long t1 = Stopwatch.GetTimestamp();
                    if (record) Add(res, "Initialize", t1 - t0, idx);
                    problem = Chk(run, cx, full, oracle.Hash[0], "초기");
                    for (int t = 0; t < n && problem == null; t++)
                    {
                        var results = new List<int[]>();
                        t0 = Stopwatch.GetTimestamp();
                        var o = run.RunTurn(turns[t].Commands, turns[t].Hash, results, expectedStatuses: oracle.Results[t].Select(x => x[0]).ToArray());
                        t1 = Stopwatch.GetTimestamp();
                        if (!o.Committed) { problem = $"턴 {t} 실패: {o.Error}"; break; }
                        if (record) Add(res, "Record", t1 - t0, idx * n + t, ops: turns[t].Commands.Length);
                        if (o.Prng != oracle.Prng[t]) problem = $"턴 {t} 난수 출력 불일치";
                        if (results.Count != oracle.Results[t].Count) problem = "턴 결과 수 불일치";
                        for (int i = 0; i < results.Count && problem == null; i++) if (!results[i].SequenceEqual(oracle.Results[t][i])) problem = $"턴 {t} 명령 {i} 결과가 기준과 다름";
                        problem = problem ?? Chk(run, cx, full, oracle.Hash[t + 1], $"턴 {t + 1} 커밋");
                    }
                    if (problem == null)
                    {
                        long? bytes = run.History.All.Any(cp => cp.PayloadBytes < 0) ? (long?)null : run.History.All.Sum(cp => cp.PayloadBytes); res.Metrics["PayloadBytes"] = bytes; res.Metrics["RetainedCheckpoints"] = run.History.Count;
                        int maxBack = Math.Min(n, depth);
                        for (int k = 1; k <= maxBack && problem == null; k++)
                        {
                            t0 = Stopwatch.GetTimestamp(); var m = run.Undo(); t1 = Stopwatch.GetTimestamp();
                            if (m != MoveResult.Ok) { problem = $"Undo {k} 실패"; break; }
                            if (record) Add(res, "Undo", t1 - t0, idx * maxBack + k - 1, ops: 1);
                            problem = Chk(run, cx, full, oracle.Hash[n - k], $"Undo {k}");
                        }
                        for (int k = maxBack - 1; k >= 0 && problem == null; k--)
                        {
                            t0 = Stopwatch.GetTimestamp(); var m = run.Redo(); t1 = Stopwatch.GetTimestamp();
                            if (m != MoveResult.Ok) { problem = "Redo 실패"; break; }
                            if (record) Add(res, "Redo", t1 - t0, idx * maxBack + (maxBack - 1 - k), ops: 1);
                            problem = Chk(run, cx, full, oracle.Hash[n - k], "Redo");
                        }
                        if (problem == null)
                        {   // Restore: 가장 오래된 유효 체크포인트로 한 번에 이동 후 최신으로 복귀
                            long oldest = run.History[0].Id, latest = run.History.Current.Id;
                            t0 = Stopwatch.GetTimestamp(); var m = run.Restore(oldest); t1 = Stopwatch.GetTimestamp();
                            if (m != MoveResult.Ok) problem = "Restore(oldest) 실패";
                            else
                            {
                                if (record) Add(res, "Restore", t1 - t0, idx, ops: 1);
                                problem = Chk(run, cx, full, oracle.Hash[n - maxBack], "Restore 오래된 지점");
                                if (problem == null && run.Restore(latest) != MoveResult.Ok) problem = "Restore(latest) 실패";
                                problem = problem ?? Chk(run, cx, full, oracle.Hash[n], "Restore 최신", true);
                            }
                        }
                        if (problem == null)
                        {   // 분기: 과거로 이동한 뒤 다른 턴을 커밋 → 기존 Redo 폐기
                            for (int k = 0; k < back && problem == null; k++) if (run.Undo() != MoveResult.Ok) problem = "분기 전 Undo 실패";
                            if (problem == null)
                            {
                                var results = new List<int[]>(); long nextId = run.History.NextCheckpointId;
                                t0 = Stopwatch.GetTimestamp();
                                var o = run.RunTurn(branchTurn.Commands, branchTurn.Hash, results, expectedStatuses: branchOracle.Results[n - back].Select(x => x[0]).ToArray());
                                t1 = Stopwatch.GetTimestamp();
                                if (!o.Committed) problem = "분기 턴 실패: " + o.Error;
                                else
                                {
                                    if (record) Add(res, "Branch", t1 - t0, idx, ops: branchTurn.Commands.Length);
                                    if (o.CheckpointId != nextId || run.History.CanRedo) problem = "분기 뒤 ID 단조 증가/Redo 폐기 위반";
                                    var want = branchOracle.Results[n - back];
                                    if (results.Count != want.Count || !results.Zip(want, (a,b) => a.SequenceEqual(b)).All(x => x)) problem = "분기 결과 불일치";
                                    problem = problem ?? Chk(run, cx, full, branchOracle.Hash[n - back + 1], "분기 커밋", true);
                                }
                            }
                        }
                    }
                    res.FinalHash = run.Session.InTick ? "" : cx.Data.HashOf(run.Session, out _);
                    if (problem == null && res.FinalHash != res.ExpectedHash) problem = "최종 분기 해시 불일치";
                }
                if (problem != null) { Finish(res, false, problem); return; }
            }
            Finish(res, true, null);
        }

        static string Chk(HistoryRunner run, RunContext cx, bool full, string expected, string what, bool force = false)
        {
            if (!full && !force) return null;
            string h = cx.Data.HashOf(run.Session, out int issues);
            if (h != expected || issues != 0) return $"{what}: 해시 불일치 (검증기 {issues})";
            run.History.Current.StateHash = h;
            return null;
        }

        // ---------------- 저장/재개방 ----------------

        static HotPathSession Reopen(DataSetContext ds, ExperimentData data, string engine, string shape, CanonicalDataSet state, string tag)
        {
            if (EngineCatalog.IsCanonical(engine)) return engine == "Collection" ? (HotPathSession)new CollectionSession(state) : new OptimizedCollectionSession(state);
            var st = EngineCatalog.StoreOf(engine, shape);
            string dir = Path.Combine(data.Scratch, "reopen-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string path = ExperimentData.WriteStore(state, ds.DatasetId, CanonicalStateHash.Compute(state), dir, st);
            return EngineCatalog.Create(engine, shape, state, (f, s) => path);
        }

        static void RunSave(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds)
        {
            string mode = row.Strategy;   // StateOnly | NativeBackup | WithHistory:<HistoryStrategy>
            bool withHistory = mode.StartsWith("WithHistory:", StringComparison.Ordinal);
            string histName = withHistory ? mode.Substring("WithHistory:".Length) : null;
            if (mode == "NativeBackup" && row.Engine != "SQLiteNative" && row.Engine != "SQLiteORM") { res.Status = ExpStatus.Unsupported; res.Reason = "Native backup은 SQLite 세션에서만 지원"; return; }
            if (withHistory && !StrategySupports(histName, row.Engine, row.Shape)) { res.Status = ExpStatus.Unsupported; res.Reason = $"{histName}은(는) {row.Engine}/{row.Shape}를 지원하지 않음"; return; }
            res.Metrics["SaveMode"] = withHistory ? "WithHistory" : mode; res.Metrics["HistoryStrategy"] = histName ?? "None";
            int n = Math.Max(2, row.Turns);
            var turns = CScenarios.HistoryTurns(ds.Fixture, ds.FixtureKeys, n, Math.Max(1, row.CommandsPerTurn), 5);
            var oracle = RunOracle(ds, cx.Data, turns);
            string saveRoot = Path.Combine(cx.Data.Scratch, "saves");
            string scratch = Path.Combine(cx.Data.Scratch, "export");
            int reps = row.Measure ? Math.Max(1, row.Iterations) : 1;
            for (int rep = -(row.Measure ? row.Warmup : 0); rep < reps; rep++)
            {
                if (cx.Stop(out var why)) { res.Status = why; res.Reason = "반복 경계에서 중단"; return; }
                bool record = row.Measure && rep >= 0; int idx = Math.Max(0, rep);
                string dir; string savedHash; string problem = null;
                var input = new GameSave.SaveInput
                {
                    SourceRoot = cx.Data.DataRoot, SaveId = "p8-" + Guid.NewGuid().ToString("N").Substring(0, 12), SourceDatasetId = ds.DatasetId, InitialHash = ds.InitialHash,
                    Engine = row.Engine, Shape = row.Shape, Seed = cx.Data.Seed, Distribution = row.Distribution,
                };
                long tCollect, tWrite;
                if (withHistory)
                {
                    using (var run = new HistoryRunner(StrategyCatalog.Create(histName, scratch), NewSession(ds, row.Engine, row.Shape), Math.Max(1, row.Depth)))
                    {
                        run.Initialize();
                        for (int t = 0; t < n; t++) if (!run.RunTurn(turns[t].Commands, turns[t].Hash, expectedStatuses: oracle.Results[t].Select(x => x[0]).ToArray()).Committed) { Finish(res, false, "저장 준비 턴 실패"); return; }
                        if (run.Undo() != MoveResult.Ok) { Finish(res, false, "저장 준비 Undo 실패"); return; }
                        input.Mode = "WithHistory"; input.HistoryStrategy = histName; input.History = run.History;
                        long t0 = Stopwatch.GetTimestamp();
                        input.State = run.Session.ExportState(scratch);
                        input.StateOf = cp => run.ExportCheckpoint(cp, scratch);
                        tCollect = Stopwatch.GetTimestamp() - t0;
                        savedHash = CanonicalStateHash.Compute(input.State);
                        t0 = Stopwatch.GetTimestamp(); dir = GameSave.Save(saveRoot, input, ds.Fixture.Master); tWrite = Stopwatch.GetTimestamp() - t0;
                        if (savedHash != oracle.Hash[n - 1]) problem = "저장 전 상태가 기준과 다름";
                    }
                }
                else
                {
                    using (var s = NewSession(ds, row.Engine, row.Shape))
                    {
                        var r = new HotResult();
                        for (int t = 0; t < n; t++) { s.BeginTick(); foreach (var c in turns[t].Commands) TraceRunner.Run(s, c, r); WorldTurn.Advance(s); s.CommitTick(); }
                        long t0 = Stopwatch.GetTimestamp(); input.State = s.ExportState(scratch); tCollect = Stopwatch.GetTimestamp() - t0;
                        savedHash = CanonicalStateHash.Compute(input.State);
                        if (mode == "NativeBackup") { input.HistoryStrategy = "SQLiteNativeBackup"; input.NativeWriter = ((SqliteSessionBase)s).BackupToFile; }
                        t0 = Stopwatch.GetTimestamp(); dir = GameSave.Save(saveRoot, input, ds.Fixture.Master); tWrite = Stopwatch.GetTimestamp() - t0;
                        if (savedHash != oracle.Hash[n]) problem = "저장 전 상태가 기준과 다름";
                    }
                }
                if (problem != null) { Finish(res, false, problem); return; }
                var files = Directory.GetFiles(dir); long bytes = files.Sum(f => new FileInfo(f).Length);
                res.Metrics["SaveFiles"] = files.Length; res.Metrics["SaveBytes"] = bytes;
                foreach (var f in files) res.Evidence.Add($"save:{Path.GetFileName(f)} sha256={Hashing.Sha256File(f)} bytes={new FileInfo(f).Length}");

                long l0 = Stopwatch.GetTimestamp();
                var load = GameSave.Load(dir, ds.DatasetId, ds.Complexity, ds.Fixture.Master, ds.InitialHash, row.Engine, row.Shape, cx.Data.Seed, row.Distribution,
                    mode == "NativeBackup" ? "SQLiteNativeBackup" : withHistory ? histName : "None");
                long l1 = Stopwatch.GetTimestamp();
                if (load.StateHash != savedHash) { Finish(res, false, "불러온 해시 불일치"); return; }
                long r0 = Stopwatch.GetTimestamp(); long r1;
                string actual;
                if (withHistory)
                {
                    using (var run = GameSave.RestoreHistory(load, StrategyCatalog.Create(histName, scratch), st => Reopen(ds, cx.Data, row.Engine, row.Shape, st, "h"), scratch))
                    {
                        r1 = Stopwatch.GetTimestamp();
                        actual = cx.Data.HashOf(run.Session, out int iss); if (iss != 0) problem = "복원 검증기 이슈";
                        if (problem == null && run.History.Cursor > 0)
                        {
                            if (run.Undo() != MoveResult.Ok || cx.Data.HashOf(run.Session, out int undoIssues) != oracle.Hash[n-2] || undoIssues != 0) problem = "복원 이력 Undo 불일치";
                            else if (run.Redo() != MoveResult.Ok || cx.Data.HashOf(run.Session, out _) != savedHash) problem = "복원 이력 Undo 후 Redo 불일치";
                        }
                        if (problem == null && (run.Redo() != MoveResult.Ok || cx.Data.HashOf(run.Session, out _) != oracle.Hash[n])) problem = "복원 이력 Redo 불일치";
                        if (problem == null)
                        {
                            var branch = CScenarios.HistoryTurns(ds.Fixture, ds.FixtureKeys, n+1, Math.Max(1,row.CommandsPerTurn),9)[0];
                            var branchOracle = RunOracle(ds,cx.Data,turns.Take(n-1).Concat(new[]{branch}).ToList());
                            if (run.Undo() != MoveResult.Ok) problem = "복원 후 분기 Undo 실패";
                            else
                            {
                                var outcome = run.RunTurn(branch.Commands,branch.Hash,expectedStatuses:branchOracle.Results[n-1].Select(x=>x[0]).ToArray());
                                if (!outcome.Committed || run.History.CanRedo || cx.Data.HashOf(run.Session,out int branchIssues)!=branchOracle.Hash[n] || branchIssues!=0) problem="복원 후 분기 해시 불일치";
                            }
                        }
                    }
                }
                else if (mode == "NativeBackup")
                {
                    var shp = (DataShape)Enum.Parse(typeof(DataShape), row.Shape);
                    using (HotPathSession s2 = row.Engine == "SQLiteNative" ? (HotPathSession)new SqliteNativeSession(load.NativeDbPath, shp) : new SqliteOrmSession(load.NativeDbPath, shp))
                    { r1 = Stopwatch.GetTimestamp(); actual = cx.Data.HashOf(s2, out int iss); if (iss != 0) problem = "복원 검증기 이슈"; }
                }
                else
                {
                    using (var s2 = Reopen(ds, cx.Data, row.Engine, row.Shape, load.State, "s"))
                    { r1 = Stopwatch.GetTimestamp(); actual = cx.Data.HashOf(s2, out int iss); if (iss != 0) problem = "복원 검증기 이슈"; }
                }
                if (problem == null && actual != (withHistory ? oracle.Hash[n - 1] : savedHash)) problem = "새 세션 해시 불일치";
                if (problem != null) { Finish(res, false, problem); return; }
                res.FinalHash = actual; res.ExpectedHash = withHistory ? oracle.Hash[n - 1] : oracle.Hash[n];
                if (record)
                {
                    Add(res, "Collect", tCollect, idx, ops: 1); Add(res, "SaveWrite", tWrite, idx, ops: 1); Add(res, "Load", l1 - l0, idx, ops: 1);
                    Add(res, "Hydrate", r1 - r0, idx, ops: 1); Add(res, "SaveLoadEndToEnd", tCollect + tWrite + (l1 - l0) + (r1 - r0), idx, ops: 1);
                }
            }
            Finish(res, true, null);
        }
    }
}
