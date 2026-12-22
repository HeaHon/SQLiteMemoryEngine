using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>
    /// 연구 B (런타임 상태 관리): Hot H01~H10, Cold C01~C10, Mixed. 기존 HotWorkload/ColdScripts/MixedTraceGenerator/TraceRunner와 11개 세션을 그대로 쓰고
    /// 기준(Collection)의 명령별 결과·최종 Canonical 해시와 대조한다. 결과 비교·해시·Export는 타이머 밖이다.
    /// </summary>
    public static class BExperiment
    {
        public static readonly string[] HotCases = HotOps.All.Select(o => o.ToString()).ToArray();
        public static readonly string[] ColdCases = ColdOps.Standalone.Select(o => o.ToString()).ToArray();
        public const string Mixed = "Mixed";

        sealed class Run
        {
            public readonly List<int[]> Results = new List<int[]>();
            public string FinalHash; public int Issues; public double HydrationMs, PrepareMs;
            public readonly List<long> Ticks = new List<long>(); public readonly List<long?> Alloc = new List<long?>();
            public int G0, G1, G2; public string Error; public ExpStatus? StopStatus;
        }

        delegate void Step(HotPathSession s, int i, HotResult r, List<int> store);

        sealed class Work
        {
            public int Warm, Meas; public Step WarmStep, MeasStep;
            public Func<int, long> OpsOf = _ => 1; public Func<int, string> Section = _ => "";
            public bool SelfAppends;      // Mixed: 틱 안에서 명령별 결과를 직접 수집
            public string TraceHash = "";
        }

        public static AttemptResult RunRow(PlanRow row, RunContext cx, AttemptResult res)
        {
            var scale = (DataScale)Enum.Parse(typeof(DataScale), row.Scale); var complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity), row.Complexity);
            var dist = (DistributionProfile)Enum.Parse(typeof(DistributionProfile), row.Distribution);
            res.Phase = ExpPhase.ValidatingInput; cx.OnPhase(res.Phase);

            bool canonical = EngineCatalog.IsCanonical(row.Engine);
            if (!canonical && !EngineCatalog.RuntimePaths().Contains((row.Engine, row.Shape))) { res.Status = ExpStatus.Unsupported; res.Reason = "알 수 없는 엔진/Shape"; return res; }
            DataSetContext ds;
            try { ds = cx.Data.Open(scale, complexity, dist, canonical ? new (V2StorageFormat, DataShape)[0] : new[] { EngineCatalog.StoreOf(row.Engine, row.Shape) }); }
            catch (MissingInputException ex) { res.Status = ExpStatus.Missing; res.Reason = ex.Message; return res; }
            res.InputHash = ds.InitialHash;
            foreach (var kv in ds.ShaBefore) res.Evidence.Add(kv.Key + " sha256=" + kv.Value);
            res.Metrics["DatasetId"] = ds.DatasetId; res.Metrics["DataVersion"] = "V2"; res.Metrics["IndexProfile"] = HotPathSession.IndexProfile;

            Work work;
            if (row.Case == Mixed) work = MixedWork(row, ds, cx, res);
            else if (row.Case.StartsWith("H", StringComparison.Ordinal))
            {
                var op = (HotOp)Enum.Parse(typeof(HotOp), row.Case);
                if (!HotOps.IsSupported(op, complexity)) { res.Status = ExpStatus.Unsupported; res.Reason = $"{row.Case}는 {complexity}에서 지원하지 않음"; return res; }
                work = HotWork(op, row, ds);
            }
            else
            {
                var op = (ColdOp)Enum.Parse(typeof(ColdOp), row.Case);
                if (!ColdOps.IsSupported(op, complexity)) { res.Status = ExpStatus.Unsupported; res.Reason = $"{row.Case}는 {complexity}에서 지원하지 않음"; return res; }
                return RunCold(op, row, cx, res, ds);
            }
            res.TraceHash = work.TraceHash;

            HotPathSession NewSession(string e, string s) => EngineCatalog.Create(e, s, ds.Canonical, ds.PathOf);
            string oracleKey = $"B|{ds.Label}|{row.Case}|{row.Warmup}|{row.Iterations}|{row.CommandsPerTurn}|{row.Depth}";
            Run expected;
            if (cx.Cache.TryGetValue(oracleKey, out var cached)) expected = (Run)cached;
            else { expected = Execute(cx.Data, work, () => NewSession("Collection", "Canonical"), timed: false); cx.Cache[oracleKey] = expected; }
            if (expected.Error != null) { res.Status = ExpStatus.Fail; res.Reason = "기준(Collection) 실행 실패: " + expected.Error; return res; }

            if (cx.Stop(out var stop)) { res.Status = stop; res.Reason = "실행 전 중단"; return res; }
            res.Phase = row.Measure ? ExpPhase.Measuring : ExpPhase.Verifying; cx.OnPhase(res.Phase);
            bool alloc = AllocProbe.Supported(out string note); res.AllocationSupported = alloc; res.AllocationNote = note;
            var run = Execute(cx.Data, work, () => NewSession(row.Engine, row.Shape), row.Measure, cx);
            if (run.Error != null) { res.Status = run.StopStatus ?? ExpStatus.Fail; res.Reason = run.Error; res.Verified = false; if (row.Measure) AddSamples(res, run, work); return res; }

            var problems = new List<string>();
            if (run.Results.Count != expected.Results.Count) problems.Add($"결과 수 {run.Results.Count} ≠ {expected.Results.Count}");
            else
                for (int i = 0; i < run.Results.Count; i++)
                    if (!run.Results[i].SequenceEqual(expected.Results[i])) { problems.Add($"측정 명령 #{i} 결과 [{string.Join(",", run.Results[i].Take(12))}] ≠ 기준 [{string.Join(",", expected.Results[i].Take(12))}]"); break; }
            if (run.FinalHash != expected.FinalHash) problems.Add("최종 Canonical 해시 불일치");
            if (run.Issues != 0) problems.Add($"검증기 이슈 {run.Issues}건");
            res.FinalHash = run.FinalHash; res.ExpectedHash = expected.FinalHash; res.Verified = problems.Count == 0;
            res.Metrics["HydrationMs"] = run.HydrationMs; res.Metrics["PrepareMs"] = run.PrepareMs; res.Metrics["Commands"] = work.Meas;
            res.GcGen0 = run.G0; res.GcGen1 = run.G1; res.GcGen2 = run.G2;

            if (row.Measure) AddSamples(res, run, work);
            // 결과 불일치가 있으면 모든 표본을 유효 집계에서 제외한다.
            if (problems.Count > 0) { foreach (var s in res.Samples) { s.Valid = false; s.FailureReason = problems[0]; } res.Status = ExpStatus.Fail; res.Reason = string.Join(" / ", problems); return res; }
            res.Measured = row.Measure && res.ValidSamples > 0; res.Status = ExpStatus.Pass;
            if (ds.ChangedInputs().Any()) { res.Status = ExpStatus.Fail; res.Reason = "입력 파일 변경 감지"; }
            return res;
        }

        static void AddSamples(AttemptResult res, Run run, Work w)
        {
            for (int i = 0; i < run.Ticks.Count; i++)
            {
                var s = Sample.FromTicks(run.Ticks[i], Stopwatch.Frequency, i); s.Ops = w.OpsOf(i); s.Section = w.Section(i); s.AllocBytes = run.Alloc[i];
                res.Samples.Add(s);
            }
        }

        // ---------------- 실행 ----------------

        static Run Execute(ExperimentData data, Work w, Func<HotPathSession> create, bool timed, RunContext cx = null)
        {
            var run = new Run(); var r = new HotResult(); var probe = new List<int>();
            try
            {
                using (var s = create()) for (int i = 0; i < w.Warm; i++) w.WarmStep(s, i, r, new List<int>());   // 워밍업은 결과를 비교하지 않는다.
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                using (var s = create())   // 모든 비교군이 같은 초기 상태에서 시작한다.
                {
                    run.HydrationMs = s.HydrationMs; run.PrepareMs = s.PrepareMs;
                    var store = new List<int>(w.Meas * 64);
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    for (int i = 0; i < w.Meas; i++)
                    {
                        if (cx != null && cx.Stop(out var why)) { run.Error = $"측정 {i}/{w.Meas}에서 {why}"; run.StopStatus = why; return run; }
                        store.Clear();
                        long a0 = timed ? AllocProbe.Read() ?? 0 : 0;
                        long t0 = Stopwatch.GetTimestamp();
                        w.MeasStep(s, i, r, store);
                        long t1 = Stopwatch.GetTimestamp();
                        long? a1 = timed ? AllocProbe.Read() : null;
                        if (!w.SelfAppends) r.AppendTo(store);
                        run.Results.Add(store.ToArray());
                        run.Ticks.Add(t1 - t0); run.Alloc.Add(timed && a1.HasValue && AllocProbe.Supported(out _) ? a1 - a0 : (long?)null);
                    }
                    run.G0 = GC.CollectionCount(0) - g0; run.G1 = GC.CollectionCount(1) - g1; run.G2 = GC.CollectionCount(2) - g2;
                    run.FinalHash = data.HashOf(s, out run.Issues);   // 측정 밖
                }
            }
            catch (Exception ex) { run.Error = ex.GetType().Name + ": " + ex.Message; }
            return run;
        }

        static Work HotWork(HotOp op, PlanRow row, DataSetContext ds)
        {
            int batch = 16;
            var w = HotWorkload.Create(ds.Canonical, op, row.Warmup, row.Iterations, batch);
            var cmds = w.Measure.Select(c => TraceCommand.FromHot(c.Op, c.EntityId, c.Key, c.Amount, c.X, c.Y, c.X2, c.Y2)).ToArray();
            return new Work
            {
                Warm = w.Warmup.Length, Meas = w.Measure.Length, TraceHash = op == HotOp.H08 ? Hashing.Sha256Text(TraceRunner.Hash(cmds) + "|" + string.Join(",", w.BatchIds) + "|" + string.Join(",", w.BatchX.Select(BitConverter.SingleToInt32Bits)) + "|" + string.Join(",", w.BatchY.Select(BitConverter.SingleToInt32Bits))) : TraceRunner.Hash(cmds),
                WarmStep = (s, i, r, st) => { var c = w.Warmup[i]; s.Execute(in c, w, r); },
                MeasStep = (s, i, r, st) => { var c = w.Measure[i]; s.Execute(in c, w, r); },
                OpsOf = i => op == HotOp.H08 ? batch : 1,   // H08은 batch 크기만큼의 이동을 한 명령으로 처리
            };
        }

        static Work MixedWork(PlanRow row, DataSetContext ds, RunContext cx, AttemptResult res)
        {
            var profile = new MixedProfile { CommandsPerTick = Math.Max(1, row.CommandsPerTurn) };
            var warm = MixedTraceGenerator.Generate(ds.Canonical, profile, row.Warmup, 1);
            var meas = MixedTraceGenerator.Generate(ds.Canonical, profile, row.Iterations, 2);
            res.Metrics["CommandsPerTick"] = profile.CommandsPerTick; res.Metrics["FrameBudgetMs"] = MixedProfile.FrameBudgetMs;
            void RunTick(HotPathSession s, TraceCommand[] tick, HotResult r, List<int> store)
            {
                s.BeginTick();
                try
                {
                    foreach (var c in tick) { TraceRunner.Run(s, c, r); if (store != null) r.AppendTo(store); }
                    s.CommitTick();
                }
                catch { s.RollbackTick(); throw; }
            }
            return new Work
            {
                Warm = warm.Ticks.Length, Meas = meas.Ticks.Length, SelfAppends = true, TraceHash = meas.Hash,
                WarmStep = (s, i, r, st) => RunTick(s, warm.Ticks[i], r, null),
                MeasStep = (s, i, r, st) => RunTick(s, meas.Ticks[i], r, st),
                OpsOf = i => meas.Ticks[i].Length,
            };
        }

        // ---------------- Cold ----------------

        static AttemptResult RunCold(ColdOp op, PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds)
        {
            var keys = ColdFixtureKeys.Pick(ds.Canonical);
            var script = ColdScripts.Script(ds.Canonical, op, keys);
            res.TraceHash = TraceRunner.Hash(script);
            bool alloc = AllocProbe.Supported(out string note); res.AllocationSupported = alloc; res.AllocationNote = note;
            HotPathSession New(string e, string s) => EngineCatalog.Create(e, s, ds.Canonical, ds.PathOf);

            // 한 반복 = 새 세션에서 스크립트 전체. 명령마다 시간을 잰다(Section = 순번+이름).
            (List<int[]> results, List<long> ticks, List<long?> allocs, string hash, int issues, string error) One(string e, string s, bool timed)
            {
                var results = new List<int[]>(); var ticks = new List<long>(); var allocs = new List<long?>(); var r = new HotResult(); string err = null;
                try
                {
                    using (var sess = New(e, s))
                    {
                        if (sess is SqliteNativeSession)   // Native statement 준비는 측정 밖: 열린 틱에서 실행하고 롤백한다 (Phase 5 규칙).
                        { sess.BeginTick(); try { foreach (var c in script) { try { TraceRunner.Run(sess, c, r); } catch (ForcedFailureException) { /* 열린 틱 안에서는 강제 실패가 예외로 올라온다: 준비 단계에서는 무시 */ } } } finally { sess.RollbackTick(); } }
                        foreach (var c in script)
                        {
                            long a0 = timed ? AllocProbe.Read() ?? 0 : 0; long t0 = Stopwatch.GetTimestamp();
                            TraceRunner.Run(sess, c, r);
                            long t1 = Stopwatch.GetTimestamp(); long? a1 = timed ? AllocProbe.Read() : null;
                            var l = new List<int>(); r.AppendTo(l); results.Add(l.ToArray());
                            ticks.Add(t1 - t0); allocs.Add(timed && alloc && a1.HasValue ? a1 - a0 : (long?)null);
                        }
                        string h = cx.Data.HashOf(sess, out int iss);
                        return (results, ticks, allocs, h, iss, null);
                    }
                }
                catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; }
                return (results, ticks, allocs, null, 0, err);
            }

            var oracle = One("Collection", "Canonical", false);
            if (oracle.error != null) { res.Status = ExpStatus.Fail; res.Reason = "기준 실행 실패: " + oracle.error; return res; }
            res.ExpectedHash = oracle.hash;
            int reps = row.Measure ? Math.Max(1, row.Iterations) : 1;
            for (int i = 0; i < row.Warmup && row.Measure; i++) One(row.Engine, row.Shape, false);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            res.Phase = row.Measure ? ExpPhase.Measuring : ExpPhase.Verifying; cx.OnPhase(res.Phase);
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            bool anyBad = false; string reason = null;
            for (int rep = 0; rep < reps; rep++)
            {
                if (cx.Stop(out var why)) { res.Status = why; res.Reason = $"반복 {rep}/{reps}에서 중단"; return res; }
                var got = One(row.Engine, row.Shape, row.Measure);
                string problem = got.error;
                if (problem == null)
                {
                    if (got.results.Count != oracle.results.Count) problem = "결과 수 불일치";
                    else for (int k = 0; k < got.results.Count && problem == null; k++) if (!got.results[k].SequenceEqual(oracle.results[k])) problem = $"명령 #{k}({script[k].Name}) 결과 불일치";
                    if (problem == null && got.hash != oracle.hash) problem = "최종 Canonical 해시 불일치";
                    if (problem == null && got.issues != 0) problem = $"검증기 이슈 {got.issues}건";
                }
                res.FinalHash = got.hash ?? "";
                if (row.Measure)
                    for (int k = 0; k < got.ticks.Count; k++)
                    {
                        var s = Sample.FromTicks(got.ticks[k], Stopwatch.Frequency, rep * script.Count + k); s.Section = $"{k}:{script[k].Name}"; s.Ops = 1; s.AllocBytes = got.allocs[k];
                        if (problem != null) { s.Valid = false; s.FailureReason = problem; }
                        res.Samples.Add(s);
                    }
                if (problem != null) { anyBad = true; reason = problem; }
            }
            res.GcGen0 = GC.CollectionCount(0) - g0; res.GcGen1 = GC.CollectionCount(1) - g1; res.GcGen2 = GC.CollectionCount(2) - g2;
            res.Verified = !anyBad; res.Measured = row.Measure && res.ValidSamples > 0;
            res.Metrics["ScriptCommands"] = script.Count; res.Metrics["Repetitions"] = reps;
            res.Status = anyBad ? ExpStatus.Fail : ExpStatus.Pass; res.Reason = reason ?? "";
            return res;
        }
    }
}
