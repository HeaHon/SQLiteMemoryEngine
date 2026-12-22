using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>Handoff §5.5 최종 집계 상태.</summary>
    public enum ExpStatus { Pass, Fail, Unsupported, Missing, Skipped, Timeout, Cancelled, NotStarted }

    /// <summary>Handoff §5.1 공통 상태. 조합 하나의 진행 단계.</summary>
    public enum ExpPhase { Planned, ValidatingInput, Preparing, Verifying, WarmingUp, Measuring, Finalizing, Done }

    public static class Hashing
    {
        public static string Sha256Text(string s)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(s)));
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read)) return Hex(sha.ComputeHash(f));
        }

        static string Hex(byte[] b) { var sb = new StringBuilder(b.Length * 2); foreach (var x in b) sb.Append(x.ToString("x2", CultureInfo.InvariantCulture)); return sb.ToString(); }
    }

    /// <summary>계획 한 행 = 비교 조합 하나. CombinationId는 논리 조건(엔진·Shape 포함)의 정규화 SHA-256이다.</summary>
    public sealed class PlanRow
    {
        public string Study;                 // A | B | C
        public string DataVersion = "V2";    // V1 | V2 | Fixture
        public string Case;                  // A-02, H03, C03, Mixed, C-R08 ...
        public string Engine = "", Shape = "", Strategy = "";
        public string Scale = "S100", Complexity = "C3_High", Distribution = "FixedV1";
        public int Seed = 42, WorkloadSeed = 100, Depth, Warmup, Iterations, Turns, CommandsPerTurn;
        public string Mode = "VerifyAndMeasure";
        public string Profile = "Smoke";
        public string CombinationId;

        public bool Verify => Mode != "Measure";
        public bool Measure => Mode != "Verify";

        /// <summary>순번(UI/행 위치)은 키에 넣지 않는다.</summary>
        public string Key() => string.Join("|", Study, DataVersion, Case, Engine, Shape, Strategy, Scale, Complexity, Distribution,
            Seed.ToString(CultureInfo.InvariantCulture), WorkloadSeed.ToString(CultureInfo.InvariantCulture), Depth.ToString(CultureInfo.InvariantCulture),
            Warmup.ToString(CultureInfo.InvariantCulture), Iterations.ToString(CultureInfo.InvariantCulture), Turns.ToString(CultureInfo.InvariantCulture),
            CommandsPerTurn.ToString(CultureInfo.InvariantCulture), Mode, Profile);

        public PlanRow Seal() { CombinationId = Hashing.Sha256Text(Key()).Substring(0, 16); return this; }
        public string Path => $"{Study}/{Case}/{Engine}/{Shape}{(Strategy.Length > 0 ? "/" + Strategy : "")}/{Scale}/{Complexity}";
    }

    public sealed class ExperimentPlan
    {
        public const int PlanVersion = 1;
        public string RunId, Profile, Mode, DataRoot;
        public int BudgetSeconds;
        public List<PlanRow> Rows = new List<PlanRow>();
        public string PlanHash;
        public readonly List<string> Problems = new List<string>();

        public ExperimentPlan Seal()
        {
            var keys = Rows.Select(r => r.CombinationId ?? r.Seal().CombinationId).OrderBy(k => k, StringComparer.Ordinal);
            PlanHash = Hashing.Sha256Text("plan.v" + PlanVersion + "|" + Mode + "|" + Profile + "|" + string.Join(",", keys));
            return this;
        }
    }

    /// <summary>samples.csv 한 행. Ticks·Frequency를 함께 기록하고 Ms는 거기서 계산한다. 미지원 지표는 null.</summary>
    public sealed class Sample
    {
        public string SampleId, CombinationId, AttemptId, Step = "Measured", FailureReason;
        public int Index;
        public bool Valid = true;
        public long Ticks, Frequency;
        public double Ms;
        public long? Ops, Rows, AllocBytes, ManagedHeap;
        public string Unit = "ms", Section = "";   // C: Record/Undo/Redo/Restore/Branch/Save/Load 같은 구간 이름
        public static Sample FromTicks(long ticks, long freq, int index, string step = "Measured")
            => new Sample { Ticks = ticks, Frequency = freq, Ms = ticks * 1000.0 / freq, Index = index, Step = step };
    }

    public sealed class AttemptResult
    {
        public PlanRow Row;
        public string AttemptId;
        public ExpStatus Status = ExpStatus.NotStarted;
        public ExpPhase Phase = ExpPhase.Planned;
        public string Reason = "";
        public bool? Verified;              // null = 검증 요청 안 함
        public bool Measured;               // 유효 측정 표본이 있는가
        public string InputHash = "", InitialHash = "", FinalHash = "", ExpectedHash = "", TraceHash = "";
        public DateTime StartUtc, EndUtc;
        public double ElapsedMs;
        public readonly List<Sample> Samples = new List<Sample>();
        public readonly SortedDictionary<string, object> Metrics = new SortedDictionary<string, object>(StringComparer.Ordinal);
        public readonly List<string> Evidence = new List<string>();   // 입력 파일 SHA-256, 보조 증적
        public int GcGen0, GcGen1, GcGen2;
        public bool AllocationSupported; public string AllocationNote = "";
        public bool Reused;                 // 재개로 이전 증적을 재사용했는가

        public int ValidSamples => Samples.Count(s => s.Valid && s.Step == "Measured");
    }

    /// <summary>통계는 항상 원시 Sample에서만 만든다. 분위수는 nearest-rank: sorted[ceil(p*n)-1].</summary>
    public sealed class StatSummary
    {
        public const string PercentileMethod = "nearest-rank";
        public int N;
        public double? Min, Max, Avg, P50, P95, P99, StdDev, TotalMs, ThroughputOpsPerSec;
        public long Ops;

        public static StatSummary Of(IEnumerable<Sample> samples)
        {
            var valid = samples.Where(s => s.Valid && s.Step == "Measured").ToList();
            var ms = valid.Select(s => s.Ms).OrderBy(x => x).ToArray();
            var r = new StatSummary { N = ms.Length };
            if (ms.Length == 0) return r;
            r.Min = ms[0]; r.Max = ms[ms.Length - 1]; r.Avg = ms.Average(); r.TotalMs = ms.Sum();
            r.P50 = Rank(ms, 0.50); r.P95 = Rank(ms, 0.95); r.P99 = Rank(ms, 0.99);
            if (ms.Length > 1) { double m = r.Avg.Value; r.StdDev = Math.Sqrt(ms.Sum(x => (x - m) * (x - m)) / (ms.Length - 1)); }
            if (valid.All(s => s.Ops.HasValue))
            {
                r.Ops = valid.Sum(s => s.Ops.Value);
                if (r.TotalMs > 0) r.ThroughputOpsPerSec = r.Ops / (r.TotalMs.Value / 1000.0);
            }
            return r;
        }

        public static double Rank(double[] sorted, double p)
        {
            int i = (int)Math.Ceiling(p * sorted.Length) - 1;
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, i))];
        }
    }

    /// <summary>할당 카운터 지원 여부를 한 번 확인한다. 미지원이면 null 및 사유를 기록한다.</summary>
    public static class AllocProbe
    {
        static bool? supported; static string note = "";
        public static bool Supported(out string reason)
        {
            if (supported == null)
            {
                try { long a = GC.GetAllocatedBytesForCurrentThread(); var junk = new byte[4096]; long b = GC.GetAllocatedBytesForCurrentThread(); supported = b > a && junk.Length == 4096; note = supported.Value ? "GC.GetAllocatedBytesForCurrentThread" : "카운터가 증가하지 않음"; }
                catch (Exception ex) { supported = false; note = "미지원: " + ex.GetType().Name; }
            }
            reason = note; return supported.Value;
        }

        public static long? Read() { try { return Supported(out _) ? GC.GetAllocatedBytesForCurrentThread() : (long?)null; } catch { return null; } }
    }

    public sealed class RunProgress
    {
        public string Study, Combination; public ExpPhase Phase; public int Done, Total; public double ElapsedSeconds;
        public override string ToString() => $"[{Done}/{Total}] {Study} {Combination} {Phase} {ElapsedSeconds:F0}s";
    }
}
