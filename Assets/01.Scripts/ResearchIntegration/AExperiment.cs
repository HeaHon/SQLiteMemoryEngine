using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SQLiteMemoryEngine.ResearchA;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>한 조합 실행에 필요한 공유 상태. 예산·취소는 조합/반복/틱 경계에서만 확인한다.</summary>
    public sealed class RunContext
    {
        public ExperimentData Data;
        public Func<bool> OverBudget = () => false;
        public Func<bool> CancelRequested = () => false;
        public Action<string> Log = _ => { };
        public Action<ExpPhase> OnPhase = _ => { };
        public readonly Dictionary<string, object> Cache = new Dictionary<string, object>();   // 같은 Run 안에서 기준(Oracle) 결과 재사용

        public bool Stop(out ExpStatus why) { why = CancelRequested() ? ExpStatus.Cancelled : ExpStatus.Timeout; return CancelRequested() || OverBudget(); }
    }

    /// <summary>연구 A (V2 Master): A-01 적재, A-02~09 조회, A-10 별도 fixture. 기존 MasterEngines/MasterLoader/MCases/MReference를 그대로 사용한다.</summary>
    public static class AExperiment
    {
        public static readonly string[] Cases = { "A-01", "A-02", "A-03", "A-04", "A-05", "A-06", "A-07", "A-08", "A-09", "A-10" };

        public static AttemptResult Run(PlanRow row, RunContext cx, AttemptResult res)
        {
            if (row.Case == "A-10") return RunA10(row, cx, res);
            var scale = (DataScale)Enum.Parse(typeof(DataScale), row.Scale); var complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity), row.Complexity);
            var dist = (DistributionProfile)Enum.Parse(typeof(DistributionProfile), row.Distribution);
            var shape = (DataShape)Enum.Parse(typeof(DataShape), row.Shape);
            var store = EngineCatalog.StoreOf(row.Engine, row.Shape);

            res.Phase = ExpPhase.ValidatingInput; cx.OnPhase(res.Phase);
            DataSetContext ds;
            try { ds = cx.Data.Open(scale, complexity, dist, new[] { store }); }
            catch (MissingInputException ex) { res.Status = ExpStatus.Missing; res.Reason = ex.Message; return res; }
            res.InputHash = ds.InitialHash;
            foreach (var kv in ds.ShaBefore) res.Evidence.Add(kv.Key + " sha256=" + kv.Value);
            res.Metrics["DatasetId"] = ds.DatasetId; res.Metrics["MasterProfile"] = "RuntimeDefaultV1";
            res.Metrics["RuntimeScale"] = row.Scale; res.Metrics["DataVersion"] = "V2";
            string dbPath = ds.PathOf(store.Item1, store.Item2);
            var master = ds.Canonical.Master;
            var counts = MasterHash.Counts(master);
            res.Metrics["MasterRecords"] = counts.Values.Sum();
            string masterHash = MasterHash.Compute(complexity, master);
            res.Metrics["MasterHashV1"] = masterHash; res.ExpectedHash = masterHash;

            if (row.Case == "A-01") RunBulk(row, cx, res, ds, dbPath, masterHash);
            else RunQuery(row, cx, res, ds, shape, dbPath);

            var changed = ds.ChangedInputs().ToList();
            if (changed.Count > 0) { res.Status = ExpStatus.Fail; res.Reason = "입력 DB/Manifest가 실행 중 변경됨: " + string.Join(", ", changed); }
            return res;
        }

        // ---------------- A-01 ----------------

        static void RunBulk(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds, string dbPath, string masterHash)
        {
            var complexity = ds.Complexity; var shape = (DataShape)Enum.Parse(typeof(DataShape), row.Shape);
            var loader = new MasterLoader(row.Engine, shape);
            res.Phase = ExpPhase.Verifying; cx.OnPhase(res.Phase);
            var br = BenchmarkRunner.MeasureWithData(loader, dbPath, out MasterData loaded);
            if (loaded == null || br.FormatName.Contains("(FAILED")) { res.Status = ExpStatus.Fail; res.Reason = "적재 실패: " + br.FormatName; return; }
            var errors = MasterLoadCheck.Verify(loaded, ds.Canonical, out string hash);
            res.FinalHash = hash;
            res.Metrics["LoadedRecords"] = loaded.TotalCount; res.Metrics["FirstLoadMs"] = br.ExecutionTimeMs; res.Metrics["RetainedBytes"] = br.RetainedMemoryBytes;
            res.Metrics["FileBytes"] = new FileInfo(dbPath).Length;
            if (errors.Count > 0) { res.Status = ExpStatus.Fail; res.Reason = string.Join(" / ", errors); res.Verified = false; return; }
            res.Verified = true;
            if (!row.Measure) { res.Status = ExpStatus.Pass; return; }

            bool alloc = AllocProbe.Supported(out string allocNote); res.AllocationSupported = alloc; res.AllocationNote = allocNote;
            res.Phase = ExpPhase.WarmingUp; cx.OnPhase(res.Phase);
            for (int i = 0; i < row.Warmup; i++)
            {
                if (cx.Stop(out var why)) { res.Status = why; res.Reason = "워밍업 중 중단"; return; }
                long t0 = Stopwatch.GetTimestamp(); var d = loader.LoadData(dbPath); long t1 = Stopwatch.GetTimestamp();
                var s = Sample.FromTicks(t1 - t0, Stopwatch.Frequency, i, "Warmup"); s.Ops = d?.TotalCount; s.Valid = d != null && MasterHash.Compute(complexity, d) == masterHash;
                res.Samples.Add(s);
                if (!s.Valid) { res.Status = ExpStatus.Fail; res.Reason = "워밍업 적재 MasterHashV1 불일치"; return; }
            }
            res.Phase = ExpPhase.Measuring; cx.OnPhase(res.Phase);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
            for (int i = 0; i < row.Iterations; i++)
            {
                if (cx.Stop(out var why)) { res.Status = why; res.Reason = $"측정 {i}/{row.Iterations}회에서 중단"; Finish(res, g0, g1, g2); return; }
                long a0 = AllocProbe.Read() ?? 0;
                long t0 = Stopwatch.GetTimestamp(); var d = loader.LoadData(dbPath); long t1 = Stopwatch.GetTimestamp();
                long? a1 = AllocProbe.Read();
                var s = Sample.FromTicks(t1 - t0, Stopwatch.Frequency, i); s.Ops = d?.TotalCount; s.Rows = d?.TotalCount; if (alloc && a1.HasValue) s.AllocBytes = a1.Value - a0;
                // 검증은 타이머 밖에서 한다. 불일치 표본은 유효 집계에서 제외한다.
                if (d == null || d.TotalCount != loaded.TotalCount || MasterHash.Compute(complexity, d) != masterHash) { s.Valid = false; s.FailureReason = "반복 적재 MasterHashV1 또는 건수 불일치"; }
                res.Samples.Add(s);
            }
            Finish(res, g0, g1, g2);
            res.Measured = res.ValidSamples > 0;
            res.Status = res.Samples.Any(s => !s.Valid) ? ExpStatus.Fail : ExpStatus.Pass;
            if (res.Status == ExpStatus.Fail) res.Reason = res.Samples.First(s => !s.Valid).FailureReason;
        }

        static void Finish(AttemptResult res, int g0, int g1, int g2)
        { res.GcGen0 = GC.CollectionCount(0) - g0; res.GcGen1 = GC.CollectionCount(1) - g1; res.GcGen2 = GC.CollectionCount(2) - g2; }

        // ---------------- A-02 ~ A-09 ----------------

        static void RunQuery(PlanRow row, RunContext cx, AttemptResult res, DataSetContext ds, DataShape shape, string dbPath)
        {
            var master = ds.Canonical.Master;
            var queries = MCases.Build(master, ds.Complexity).Where(q => q.Id == row.Case).ToList();
            if (queries.Count == 0)
            {
                res.Status = ExpStatus.Unsupported;
                res.Reason = row.Case == "A-06" ? $"{ds.Complexity}에서는 ItemEffectLink·EffectDefinition 모델이 비활성" : row.Case == "A-07" ? $"{ds.Complexity}에서는 QuestDefinition·QuestReward 모델이 비활성" : "이 Complexity에 해당 케이스가 없음";
                return;
            }
            bool alloc = AllocProbe.Supported(out string allocNote); res.AllocationSupported = alloc; res.AllocationNote = allocNote;
            int rowsTotal = 0;
            using (var session = new MasterQuerySession(MasterEngines.Open(row.Engine, shape, dbPath)))
            {
                foreach (var q in queries)
                {
                    if (cx.Stop(out var stop)) { res.Status = stop; res.Reason = "쿼리 경계에서 중단"; return; }
                    var spec = MasterEngines.Spec(q);
                    res.Phase = ExpPhase.Preparing; cx.OnPhase(res.Phase);
                    session.Prepare(spec);
                    var expected = MasterQuerySession.ToQueryResult(MReference.Run(master, q), q);
                    res.Phase = ExpPhase.Verifying; cx.OnPhase(res.Phase);
                    var actual = session.ExecuteForVerification(spec);
                    string diff = MResultAdapter.Compare(expected, actual, q);
                    if (diff != null) { res.Verified = false; res.Status = ExpStatus.Fail; res.Reason = q.Label + ": " + diff; return; }
                    res.Verified = true; rowsTotal += actual.Rows?.Count ?? 0;
                    res.Metrics["Rows:" + q.Label] = actual.Rows?.Count ?? 0;
                    if (!row.Measure) continue;

                    res.Phase = ExpPhase.WarmingUp; cx.OnPhase(res.Phase);
                    for (int i = 0; i < row.Warmup; i++)
                    {
                        long t0 = Stopwatch.GetTimestamp(); var w = session.ExecuteForMeasurement(spec); long t1 = Stopwatch.GetTimestamp();
                        string wd = w == null || !w.IsSuccess ? "실행 실패" : MResultAdapter.Compare(expected, w, q);
                        var s = Sample.FromTicks(t1 - t0, Stopwatch.Frequency, i, "Warmup"); s.Section = q.Label; s.Valid = wd == null; s.FailureReason = wd;
                        res.Samples.Add(s);
                        if (wd != null) { res.Status = ExpStatus.Fail; res.Reason = q.Label + " 워밍업 결과 불일치: " + wd; return; }
                    }
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    res.Phase = ExpPhase.Measuring; cx.OnPhase(res.Phase);
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    for (int i = 0; i < row.Iterations; i++)
                    {
                        if (cx.Stop(out var why)) { res.Status = why; res.Reason = $"{q.Label} 측정 {i}/{row.Iterations}회에서 중단"; Finish(res, g0, g1, g2); return; }
                        long a0 = AllocProbe.Read() ?? 0;
                        long t0 = Stopwatch.GetTimestamp(); var r = session.ExecuteForMeasurement(spec); long t1 = Stopwatch.GetTimestamp();
                        long? a1 = AllocProbe.Read();
                        var s = Sample.FromTicks(t1 - t0, Stopwatch.Frequency, i); s.Section = q.Label; s.Ops = 1; s.Rows = r?.Rows?.Count;
                        if (alloc && a1.HasValue) s.AllocBytes = a1.Value - a0;
                        string d = r == null || !r.IsSuccess ? "실행 실패: " + r?.ErrorMessage : MResultAdapter.Compare(expected, r, q);
                        if (d != null) { s.Valid = false; s.FailureReason = d; }
                        res.Samples.Add(s);
                    }
                    Finish(res, g0, g1, g2);
                }
            }
            res.Metrics["RowsVerified"] = rowsTotal;
            res.Measured = row.Measure && res.ValidSamples > 0;
            bool bad = res.Samples.Any(s => !s.Valid);
            res.Status = bad ? ExpStatus.Fail : ExpStatus.Pass;
            if (bad) res.Reason = res.Samples.First(s => !s.Valid).FailureReason;
        }

        // ---------------- A-10 (MasterAttributeFixtureV1, 발행 V2와 분리) ----------------

        static AttemptResult RunA10(PlanRow row, RunContext cx, AttemptResult res)
        {
            res.Metrics["DataVersion"] = "Fixture:" + MasterAttributeFixture.Name;
            var errs = MasterAttributeFixture.SelfCheck(); errs.AddRange(MasterAttributeFixture.RejectionCheck());
            string dir = Path.Combine(cx.Data.Scratch, "a10");
            Directory.CreateDirectory(dir);
            string format = row.Engine == "LiteDB" ? "LiteDB" : "SQLite"; var shape = (DataShape)Enum.Parse(typeof(DataShape), row.Shape);
            MasterAttributeFixture.Build(dir, format, shape);
            string path = Path.Combine(dir, MasterAttributeFixture.FileName(format, shape));
            res.Phase = ExpPhase.Verifying; cx.OnPhase(res.Phase);
            var actual = MasterAttributeFixture.Read(row.Engine, path, shape);
            string diff = MStrict.Compare(MasterAttributeFixture.Expected(), actual, "A-10");
            res.Verified = errs.Count == 0 && diff == null;
            res.Status = res.Verified == true ? ExpStatus.Pass : ExpStatus.Fail;
            res.Reason = res.Verified == true ? "" : string.Join(" / ", errs.Concat(diff == null ? new string[0] : new[] { diff }));
            res.Metrics["FixtureRows"] = actual.Rows.Count;
            return res;
        }
    }
}
