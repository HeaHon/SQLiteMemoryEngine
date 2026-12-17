using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LiteDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 3.7 V2 전수 검증. Seed 42의 144개 묶음을 Phase 3.6 계획·실행기로 발행·재사용하고, 별도 최종 재개방 패스로 검증한다.
/// S100K는 Canonical 생성·Write·최종 재개방 구간의 Unity 프로세스 메모리를 샘플링한다. 대표 변경·롤백은 S100/C2/FixedV1 복제본에서 실행한다.
/// 실행: Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchDataPhase37Validation.RunPhase37
///   -sme37Mode BuildAndVerify|VerifyOnly|Representative|Regression -sme37OutputRoot &lt;짧은 루트&gt; -sme37ReportRoot &lt;보고 경로&gt;
///   [-sme37CandidateRoot &lt;기존 StreamingAssets(읽기 전용)&gt;] [-sme37MeasureRoot &lt;빈 측정 루트&gt;]
///   [-sme37CancelFile &lt;생성되면 안전 지점에서 중단할 파일&gt;]
///   [-sme37Scales S100,S1K] [-sme37Complexities C1_Low,...] [-sme37Distributions FixedV1,...] [-sme37Stores SQLite/Relational,...] [-sme37Source "&lt;커밋·작업 트리&gt;"]
/// </summary>
public static class ResearchDataPhase37Validation
{
    const int Seed = 42;
    const int SampleIntervalMs = 100;

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string runId, reportRoot, runLogPath, evidenceId;

    // ---------------- 진입점 ----------------

    public static void RunPhase37()
    {
        int exitCode;
        passed = failed = 0;
        log.Clear();
        runLogPath = null;
        runId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        try
        {
            var args = Args();
            string mode = Arg(args, "Mode", "BuildAndVerify");
            string outputRoot = Full(Arg(args, "OutputRoot", null) ?? throw new ArgumentException("-sme37OutputRoot 필요"));
            string reportBase = Full(Arg(args, "ReportRoot", null) ?? throw new ArgumentException("-sme37ReportRoot 필요"));
            string candidateRoot = Arg(args, "CandidateRoot", null);
            string measureRoot = Arg(args, "MeasureRoot", null);
            if (candidateRoot != null) candidateRoot = Full(candidateRoot);
            if (measureRoot != null) measureRoot = Full(measureRoot);
            bool writesOutput = mode == "BuildAndVerify" || mode == "Regression";
            if (!writesOutput && mode != "VerifyOnly" && mode != "Representative")
                throw new ArgumentException("알 수 없는 모드: " + mode);
            ValidateLocations(outputRoot, reportBase, candidateRoot, writesOutput ? measureRoot : null, writesOutput, Application.streamingAssetsPath);
            var full = V2DatasetPlanner.All(outputRoot, Seed);
            var plan = Filter(full, args);
            if (writesOutput)
                foreach (var item in plan.Items) EnsureNoReparsePoints(item.Directory);

            var environment = CaptureEnvironment(mode, outputRoot, candidateRoot, measureRoot, args, plan.Count);
            SetEvidenceScope(reportBase, (JObject)environment["Identity"]);
            string cancelFile = Full(Arg(args, "CancelFile", Path.Combine(reportRoot, "cancel.request")));
            string lockPath = Path.Combine(reportRoot, ".lock");
            EnsureNoReparsePoints(lockPath);
            using var reportLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            runLogPath = Path.Combine(reportRoot, "runs", runId + ".log");

            Log($"[Phase3.7] run {runId}, mode {mode}, PID {Process.GetCurrentProcess().Id}");
            Log($"[Phase3.7] Seed {Seed}, MasterProfile RuntimeDefaultV1, 출력 {outputRoot}, 보고 {reportRoot}, 후보 {candidateRoot ?? "-"}, 측정 {measureRoot ?? "-"}");
            Log($"[Phase3.7] 증적 {evidenceId}, 취소 파일 {cancelFile}");
            Log($"[Phase3.7] 선택: Scale [{Sel(args, "Scales")}], Complexity [{Sel(args, "Complexities")}], Distribution [{Sel(args, "Distributions")}], Store [{Sel(args, "Stores")}] → {plan.Count}개 / 전체 {full.Count}개");
            WritePlan(full, outputRoot);
            environment["CancelFile"] = cancelFile;
            WriteEnvironment(environment);

            using (var cancellation = new BatchCancellation(cancelFile))
            using (var sampler = new MemorySampler())
            {
                CheckSampler(sampler);
                if (mode == "BuildAndVerify" || mode == "VerifyOnly")
                    RunMatrix(plan, candidateRoot, measureRoot, mode == "VerifyOnly", sampler, cancellation);
                else if (mode == "Representative")
                    RunRepresentative(outputRoot);
                else
                    RunRegressions(outputRoot, reportBase, (JObject)environment["Identity"], sampler);
            }
            if (mode != "Regression") WriteSummary(full);
            Log($"[Phase3.7] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Log("[Phase3.7] 예상 밖 예외: " + ex);
            Debug.LogError(log.ToString());
            exitCode = 2;
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 인자·공통 ----------------

    static Dictionary<string, string> Args()
    {
        var a = Environment.GetCommandLineArgs();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < a.Length - 1; i++)
            if (a[i].StartsWith("-sme37", StringComparison.OrdinalIgnoreCase)) map[a[i].Substring(6)] = a[i + 1];
        return map;
    }

    static string Arg(Dictionary<string, string> a, string key, string fallback) => a.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
    static string Sel(Dictionary<string, string> a, string key) => Arg(a, key, "전체");
    static string Full(string p)
    {
        string full = Path.GetFullPath(p);
        string root = Path.GetPathRoot(full);
        return full.Length == root.Length ? root : full.TrimEnd('\\', '/');
    }

    static readonly StringComparison PathComparison = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    static bool IsInside(string root, string path)
    {
        string r = Full(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string p = Full(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return p.StartsWith(r, PathComparison);
    }

    static bool Overlaps(string left, string right) => IsInside(left, right) || IsInside(right, left);

    static void EnsureNoReparsePoints(string path)
    {
        for (string entry = Full(path); entry != null; entry = Path.GetDirectoryName(entry))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(entry); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("쓰기 경로에 심볼릭 링크 또는 연결 지점이 있음: " + entry);
        }
    }

    static void ValidateLocations(string output, string reports, string candidate, string measurement, bool writesOutput, string streamingAssets)
    {
        string v2 = V2DatasetPath.V2Root(output);
        if (Overlaps(reports, v2) || (measurement != null && (Overlaps(measurement, v2) || Overlaps(measurement, reports))))
            throw new ArgumentException("V2 발행, 보고, 별도 측정 경로는 겹칠 수 없음");
        foreach (string path in new[] { writesOutput ? v2 : null, reports, measurement }.Where(p => p != null))
        {
            bool streamingComponent = Full(path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase));
            if (streamingComponent || Overlaps(path, streamingAssets) || (candidate != null && Overlaps(path, candidate)))
                throw new ArgumentException("기존 발행 위치는 읽기 전용: " + path);
            EnsureNoReparsePoints(path);
        }
    }

    sealed class BatchCancellation : IDisposable
    {
        readonly string path;
        readonly CancellationTokenSource source = new CancellationTokenSource();

        public BatchCancellation(string path) => this.path = path;
        public CancellationToken Token => source.Token;
        public void Checkpoint()
        {
            if (File.Exists(path)) source.Cancel();
            source.Token.ThrowIfCancellationRequested();
        }

        public void Dispose() => source.Dispose();
    }

    static bool IsOutOfMemory(Exception error)
    {
        for (var cause = error; cause != null; cause = cause.InnerException)
            if (cause is OutOfMemoryException) return true;
        return false;
    }

    static bool IsInterruption(Exception error) =>
        error is OperationCanceledException || (error as V2ArtifactException)?.Stage == V2BuildStage.Cancelled || IsOutOfMemory(error);

    static void Log(string line)
    {
        log.AppendLine(line);
        if (runLogPath != null) File.AppendAllText(runLogPath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        Log($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static string Json(object o) => JsonConvert.SerializeObject(o, Formatting.Indented, new Newtonsoft.Json.Converters.StringEnumConverter());
    static void WriteJson(string path, object o) => WriteReport(path, Json(o));

    static void WriteReport(string path, string contents)
    {
        EnsureNoReparsePoints(path);
        File.WriteAllText(path, contents, new UTF8Encoding(false));
    }

    static string FileSha(string path)
    {
        using (var sha = SHA256.Create())
        using (var s = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
    }

    static string Key(V2PlanItem i) => $"seed{i.Spec.DataSeed}_{i.Format}_{i.Shape}_{i.Spec.RuntimeScale}_{i.Spec.Complexity}_{i.Spec.Distribution}";

    static V2Plan Filter(V2Plan full, Dictionary<string, string> args)
    {
        HashSet<string> Set(string key) => a(key) == null ? null : new HashSet<string>(a(key).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
        string a(string key) => Arg(args, key, null);
        var scales = Set("Scales"); var cx = Set("Complexities"); var dist = Set("Distributions"); var stores = Set("Stores");
        var plan = new V2Plan { OutputRoot = full.OutputRoot, Seed = full.Seed };
        foreach (var g in full.Groups)
        {
            if (scales != null && !scales.Contains(g.Spec.RuntimeScale.ToString())) continue;
            if (cx != null && !cx.Contains(g.Spec.Complexity.ToString())) continue;
            if (dist != null && !dist.Contains(g.Spec.Distribution.ToString())) continue;
            var items = g.Items.Where(i => stores == null || stores.Contains($"{i.Format}/{i.Shape}")).ToList();
            if (items.Count > 0) plan.Groups.Add(new V2PlanGroup { Spec = g.Spec, DatasetId = g.DatasetId, Items = items });
        }
        if (plan.Count == 0) throw new ArgumentException("선택한 필터에 해당하는 조합이 없음");
        return plan;
    }

    static IV2FormatBuilder NewBuilder(V2StorageFormat f, DataShape s)
    {
        if (f == V2StorageFormat.SQLite && s == DataShape.Relational) return new SqliteV2FormatBuilder();
        if (f == V2StorageFormat.SQLite && s == DataShape.Document) return new SqliteDocumentV2FormatBuilder();
        if (f == V2StorageFormat.SQLite && s == DataShape.Sparse) return new SqliteSparseV2FormatBuilder();
        if (f == V2StorageFormat.LiteDB && s == DataShape.Relational) return new LiteDbRelationalV2FormatBuilder();
        if (f == V2StorageFormat.LiteDB && s == DataShape.Document) return new LiteDbV2FormatBuilder();
        if (f == V2StorageFormat.LiteDB && s == DataShape.Sparse) return new LiteDbSparseV2FormatBuilder();
        throw new ArgumentException($"지원하지 않는 조합 {f} × {s}");
    }

    static Dictionary<string, long> LogicalDict(LogicalRecordCounts c) =>
        typeof(LogicalRecordCounts).GetFields().ToDictionary(f => f.Name, f => Convert.ToInt64(f.GetValue(c)));

    static bool SameDict(Dictionary<string, long> a, Dictionary<string, long> b) =>
        a != null && b != null && a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    // ---------------- 계획·환경 기록 ----------------

    static void WritePlan(V2Plan full, string outputRoot)
    {
        var keys = full.Items.Select(i => new
        {
            Key = Key(i), i.Spec.DataSeed, Format = i.Format.ToString(), Shape = i.Shape.ToString(), Scale = i.Spec.RuntimeScale.ToString(),
            Complexity = i.Spec.Complexity.ToString(), Distribution = i.Spec.Distribution.ToString(), i.DatasetId, FinalPath = i.Directory,
        }).ToList();
        Check("계획: 144개 고유 키·경로, 24개 DatasetId",
            keys.Count == 144 && keys.Select(k => k.Key).Distinct().Count() == 144 && keys.Select(k => k.FinalPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 144 &&
            keys.Select(k => k.DatasetId).Distinct().Count() == 24);
        WriteJson(Path.Combine(reportRoot, "plan.json"), new { Seed, MasterProfile = "RuntimeDefaultV1", OutputRoot = outputRoot, Count = keys.Count, Keys = keys });
    }

    static void SetEvidenceScope(string reportBase, JObject identity)
    {
        using (var sha = SHA256.Create())
            evidenceId = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity.ToString(Formatting.None))))
                .Replace("-", "").ToLowerInvariant();
        reportRoot = Path.Combine(reportBase, evidenceId.Substring(0, 32));
        foreach (var name in new[] { "items", "groups", "runs" })
        {
            string path = Path.Combine(reportRoot, name);
            EnsureNoReparsePoints(path);
            Directory.CreateDirectory(path);
        }
    }

    static JObject CaptureEnvironment(string mode, string outputRoot, string candidateRoot, string measureRoot, Dictionary<string, string> args, int selected)
    {
        string sqliteVersion;
        using (var c = new SQLiteConnection(":memory:")) sqliteVersion = c.ExecuteScalar<string>("SELECT sqlite_version()");
        var drive = new DriveInfo(Path.GetPathRoot(outputRoot));
        var measurementDrive = new DriveInfo(Path.GetPathRoot(measureRoot ?? outputRoot));
        var identity = new
        {
            OutputRoot = PathComparison == StringComparison.OrdinalIgnoreCase ? outputRoot.ToUpperInvariant() : outputRoot,
            Machine = Environment.MachineName, Unity = Application.unityVersion,
            Os = SystemInfo.operatingSystem, OsArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString(), Runtime = RuntimeInformation.FrameworkDescription,
            Cpu = SystemInfo.processorType, CpuCount = SystemInfo.processorCount, RamMB = SystemInfo.systemMemorySize,
            FileSystem = drive.DriveFormat, MeasurementDrive = measurementDrive.Name, MeasurementFileSystem = measurementDrive.DriveFormat,
            SQLite = sqliteVersion, SqliteNet = typeof(SQLiteConnection).Assembly.GetName().Version.ToString(),
            LiteDB = typeof(LiteDatabase).Assembly.GetName().Version.ToString(),
            SchemaVersion = CanonicalDataSet.SchemaVersion, GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
            HashFormatVersion = CanonicalStateHash.FormatVersion, StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
            EditorAssembly = typeof(ResearchDataPhase37Validation).Module.ModuleVersionId,
            StorageAssembly = typeof(V2DatasetBuilder).Module.ModuleVersionId, SampleIntervalMs,
        };
        return JObject.FromObject(new
        {
            RunId = runId, Mode = mode, Pid = Process.GetCurrentProcess().Id, StartedUtc = DateTime.UtcNow.ToString("o"),
            Identity = identity, Drive = drive.Name, FreeBytes = drive.AvailableFreeSpace, TotalBytes = drive.TotalSize,
            OutputRoot = outputRoot, CandidateRoot = candidateRoot, MeasureRoot = measureRoot,
            Source = Arg(args, "Source", "-"), Arguments = args, Selected = selected,
        });
    }

    static void WriteEnvironment(JObject env)
    {
        env["EvidenceId"] = evidenceId;
        env["ReportRoot"] = reportRoot;
        WriteJson(Path.Combine(reportRoot, "runs", runId + ".environment.json"), env);
        var id = env["Identity"];
        Log($"[Phase3.7] 환경: Unity {id["Unity"]}, {id["Os"]} {id["OsArchitecture"]}, CPU {id["Cpu"]} ×{id["CpuCount"]}, RAM {id["RamMB"]} MB, " +
            $"{id["FileSystem"]} 여유 {(long)env["FreeBytes"] / (1L << 30)} GiB, SQLite {id["SQLite"]}, LiteDB {id["LiteDB"]}, 소스 {env["Source"]}");
    }

    // ---------------- 메모리 샘플러 ----------------

    public sealed class MemorySegment
    {
        public string Name, RunId, Note, Source, Api;
        public int Pid, TargetIntervalMs, Samples;
        public double DurationMs, MeanIntervalMs, MaxIntervalMs;
        public long WorkingSetStart, WorkingSetMax, WorkingSetEnd, WorkingSetMaxMinusStart;
        public long PrivateStart, PrivateMax, PrivateEnd, PrivateMaxMinusStart;
        public long ManagedHeapEstimateStart, ManagedHeapEstimateEnd;
        public bool Complete;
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

    const string ApiProcess = "Process.Refresh + WorkingSet64/PrivateMemorySize64";
    const string ApiWin32 = "K32GetProcessMemoryInfo WorkingSetSize/PrivateUsage (Unity Mono의 Process 값이 0이라 같은 PID의 OS 카운터를 직접 읽음)";

    sealed class MemorySampler : IDisposable
    {
        readonly Process proc = Process.GetCurrentProcess();
        readonly object gate = new object();
        readonly Thread thread;
        readonly Stopwatch clock = Stopwatch.StartNew();
        volatile bool stop;
        MemorySegment active;
        readonly List<double> times = new List<double>();

        public MemorySampler()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "SME37 memory sampler" };
            thread.Start();
        }

        public bool Active { get { lock (gate) return active != null; } }

        void Loop()
        {
            while (!stop)
            {
                Thread.Sleep(SampleIntervalMs);
                lock (gate) if (active != null) Take();
            }
        }

        void Take()
        {
            proc.Refresh();
            long ws = proc.WorkingSet64, pv = proc.PrivateMemorySize64;
            var s = active;
            s.Api = ApiProcess;
            if (ws <= 0 || pv <= 0)
            {
                var c = new ProcessMemoryCountersEx { cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>() };
                if (K32GetProcessMemoryInfo(proc.Handle, out c, c.cb))
                {
                    ws = (long)c.WorkingSetSize.ToUInt64();
                    pv = (long)c.PrivateUsage.ToUInt64();
                    s.Api = ApiWin32;
                }
            }
            if (s.Samples == 0) { s.WorkingSetStart = ws; s.PrivateStart = pv; }
            s.WorkingSetMax = Math.Max(s.WorkingSetMax, ws);
            s.PrivateMax = Math.Max(s.PrivateMax, pv);
            s.WorkingSetEnd = ws; s.PrivateEnd = pv;
            s.Samples++;
            times.Add(clock.Elapsed.TotalMilliseconds);
        }

        public void Begin(string name, string source)
        {
            lock (gate)
            {
                times.Clear();
                active = new MemorySegment
                {
                    Name = name, Source = source, RunId = runId, Pid = proc.Id, TargetIntervalMs = SampleIntervalMs,
                    ManagedHeapEstimateStart = GC.GetTotalMemory(false),
                };
                Take();
            }
        }

        public MemorySegment End(bool complete = true, string note = null)
        {
            lock (gate)
            {
                var s = active;
                if (s == null) return null;
                Take();
                active = null;
                s.ManagedHeapEstimateEnd = GC.GetTotalMemory(false);
                s.DurationMs = times.Last() - times.First();
                var gaps = times.Zip(times.Skip(1), (a, b) => b - a).ToList();
                s.MeanIntervalMs = gaps.Count == 0 ? 0 : gaps.Average();
                s.MaxIntervalMs = gaps.Count == 0 ? 0 : gaps.Max();
                s.WorkingSetMaxMinusStart = s.WorkingSetMax - s.WorkingSetStart;
                s.PrivateMaxMinusStart = s.PrivateMax - s.PrivateStart;
                s.Complete = complete && s.Samples >= 2 && s.WorkingSetStart > 0 && s.PrivateStart > 0;
                s.Note = note;
                return s;
            }
        }

        public void Dispose()
        {
            stop = true;
            thread.Join(1000);
        }
    }

    static void CheckSampler(MemorySampler sampler)
    {
        sampler.Begin("SamplerSelfCheck", "self-check");
        var block = new byte[64 << 20];
        for (int i = 0; i < block.Length; i += 4096) block[i] = 1;
        Thread.Sleep(350);
        var s = sampler.End();
        GC.KeepAlive(block);
        Check($"메모리 샘플러: WorkingSet64·PrivateMemorySize64 판독, 샘플 {s.Samples}개, 평균 간격 {s.MeanIntervalMs:F0} ms",
            s.Complete && s.Samples >= 3 && s.WorkingSetMax >= s.WorkingSetStart && s.PrivateMax > 0, Json(s));
    }

    // ---------------- 결과 기록 ----------------

    public sealed class CandidateCheck
    {
        public string SourcePath, Status, Stage, Message, DbSha256, ManifestSha256;
        public bool SourcePreserved;
    }

    public sealed class ItemRecord
    {
        public string Key, DatasetId, EvidenceId, RunId, FirstRunId, Origin, FirstOrigin, Status, RunnerStatus, Stage, Error, SourcePath, FinalPath, LogPath;
        public int DataSeed; public string Format, Shape, Scale, Complexity, Distribution;
        public int SchemaVersion, GeneratorVersion, HashFormatVersion; public int? StorageSchemaVersion;
        public string ExpectedHash, RestoredHash, ManifestHash;
        public bool RequestMatch, VersionMatch, HashMatch, LogicalMatch, DistributionMatch, PhysicalMatchesBuilder;
        public Dictionary<string, long> LogicalCounts, PhysicalCounts;
        public long PhysicalTotal, DbBytes;
        public string DbSha256, ManifestSha256;
        public double RunnerMs, FinalVerifyMs;
        public CandidateCheck Candidate;
        public MemorySegment GenerateMemory, WriteMemory, FinalReopenMemory;
        public string UpdatedUtc;
    }

    static string ItemPath(string key) => Path.Combine(reportRoot, "items", key + ".json");

    static ItemRecord LoadItem(V2PlanItem item)
    {
        string key = Key(item);
        var p = ItemPath(key);
        if (!File.Exists(p)) return null;
        EnsureNoReparsePoints(p);
        var r = JsonConvert.DeserializeObject<ItemRecord>(File.ReadAllText(p));
        return r?.EvidenceId == evidenceId && r.Key == key && r.DatasetId == item.DatasetId &&
               string.Equals(r.FinalPath, item.Directory, PathComparison) ? r : null;
    }

    static void SaveItem(ItemRecord r)
    {
        r.UpdatedUtc = DateTime.UtcNow.ToString("o");
        // 현재 상태는 키별 파일, 이력은 덮어쓰지 않는 append-only 파일.
        WriteJson(ItemPath(r.Key), r);
        string history = Path.Combine(reportRoot, "history.jsonl");
        EnsureNoReparsePoints(history);
        File.AppendAllText(history, JsonConvert.SerializeObject(r, new Newtonsoft.Json.Converters.StringEnumConverter()) + "\n", new UTF8Encoding(false));
    }

    // ---------------- 전수 발행·검증 ----------------

    static void RunMatrix(V2Plan plan, string candidateRoot, string measureRoot, bool verifyOnly, MemorySampler sampler,
        BatchCancellation cancellation, Action<V2PlanItem, V2BuildStage> onStage = null)
    {
        Log($"[Phase3.7] {(verifyOnly ? "검증 전용" : "발행·재사용·최종 검증")} — 논리 요청 {plan.Groups.Count}개, 묶음 {plan.Count}개");
        bool stopped = false;
        foreach (var group in plan.Groups)
        {
            string gl = $"{group.Spec.RuntimeScale}/{group.Spec.Complexity}/{group.Spec.Distribution}";
            if (stopped)
            {
                foreach (var item in group.Items) MarkNotRun(item, "앞선 중단으로 미실행");
                continue;
            }
            // 디스크 여유: S100K는 묶음 6개 + staging 여유를 요구한다.
            long need = group.Spec.RuntimeScale == DataScale.S100K ? 40L << 30 : 4L << 30;
            long free = new DriveInfo(Path.GetPathRoot(plan.OutputRoot)).AvailableFreeSpace;
            if (!verifyOnly && free < need)
            {
                Log($"[Phase3.7] {gl}: 여유 공간 {free:N0} B < 필요 {need:N0} B — 안전 지점에서 중단");
                Check($"{gl} 디스크 여유", false, $"{free:N0} < {need:N0}");
                stopped = true;
                foreach (var item in group.Items) MarkNotRun(item, "디스크 여유 부족으로 미실행");
                continue;
            }

            bool measure = group.Spec.RuntimeScale == DataScale.S100K;
            bool allMissing = verifyOnly && group.Items.All(i => !Directory.Exists(i.Directory) && !File.Exists(i.Directory));
            CanonicalGenerationResult canonical = null;
            MemorySegment genMem = null;
            var gsw = Stopwatch.StartNew();
            try
            {
                cancellation.Checkpoint();
                if (!allMissing)
                {
                    // 이전 요청의 잔여 객체는 메모리 측정 구간 밖에서 정리한다.
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    if (measure) sampler.Begin("Generate", "main");
                    canonical = CanonicalDataGenerator.Generate(group.Spec);
                    cancellation.Checkpoint();
                    if (measure) genMem = sampler.End();
                }
            }
            catch (Exception ex)
            {
                if (measure && sampler.Active) genMem = sampler.End(false, ex.GetType().Name);
                Log($"[Phase3.7] {gl}: Canonical 생성 실패 {ex}");
                Check($"{gl}: Canonical 생성", false, ex.Message);
                stopped = IsInterruption(ex);
                if (stopped)
                {
                    var r = Base(group.Items[0]);
                    r.Stage = "Generate";
                    r.GenerateMemory = genMem;
                    RecordInterruption(r, ex);
                    SaveItem(r);
                    foreach (var item in group.Items.Skip(1)) MarkNotRun(item, "앞선 중단으로 미실행");
                }
                else
                    foreach (var item in group.Items)
                    {
                        var r = Base(item);
                        r.Status = "Failed"; r.Stage = "Generate"; r.Error = ex.Message; r.GenerateMemory = genMem;
                        SaveItem(r);
                    }
                continue;
            }
            Log($"[Phase3.7] {gl} DatasetId {group.DatasetId} 해시 {canonical?.Manifest.CanonicalStateHash ?? "-"} 생성 {gsw.Elapsed.TotalSeconds:F1}s" +
                (genMem != null ? $", WS {genMem.WorkingSetStart:N0}→max {genMem.WorkingSetMax:N0}, Private {genMem.PrivateStart:N0}→max {genMem.PrivateMax:N0}" : ""));

            var records = new List<ItemRecord>();
            foreach (var item in group.Items)
            {
                if (stopped)
                {
                    MarkNotRun(item, "앞선 중단으로 미실행");
                    continue;
                }
                var r = Base(item);
                r.GenerateMemory = genMem;
                try
                {
                    cancellation.Checkpoint();
                    if (verifyOnly)
                        VerifyOnlyItem(r, item, canonical, sampler, measure, cancellation);
                    else
                        ProcessItem(r, item, group, canonical, plan.OutputRoot, candidateRoot, measureRoot, sampler, measure, cancellation, onStage);
                }
                catch (Exception ex) when (IsInterruption(ex))
                {
                    stopped = true;
                    RecordInterruption(r, ex);
                }
                SaveItem(r);
                records.Add(r);
                Log($"    {r.Key}: {r.Status} ({r.Origin}{(r.Stage != null ? ", " + r.Stage : "")}) 해시 {r.RestoredHash?.Substring(0, 12)}… 물리 {r.PhysicalTotal:N0} 크기 {r.DbBytes:N0} B" +
                    $" {r.RunnerMs / 1000:F1}s+{r.FinalVerifyMs / 1000:F1}s" + (r.Error != null ? " — " + Short(r.Error) : "") +
                    (r.WriteMemory != null ? $" | Write WS max {r.WriteMemory.WorkingSetMax:N0} Private max {r.WriteMemory.PrivateMax:N0} ({r.WriteMemory.Samples} 샘플)" : "") +
                    (r.FinalReopenMemory != null ? $" | Reopen WS max {r.FinalReopenMemory.WorkingSetMax:N0} Private max {r.FinalReopenMemory.PrivateMax:N0} ({r.FinalReopenMemory.Samples} 샘플)" : ""));
                Check($"{r.Key}: 최종 재개방 Verified", r.Status == "Verified", $"{r.Status} {r.Stage} {r.Error}");
                if (measure && !verifyOnly && !stopped)
                    Check($"{r.Key}: S100K Write·최종 재개방 메모리 증적", r.WriteMemory?.Complete == true && r.FinalReopenMemory?.Complete == true);
            }
            canonical = null;

            // 같은 DatasetId 여섯 조합의 논리 결과 일치
            if (records.Count == group.Items.Count)
            {
                var ok = records.Where(r => r.Status == "Verified").ToList();
                bool consistent = ok.Count == records.Count && ok.Select(r => r.RestoredHash).Distinct().Count() == 1 &&
                                  ok.All(r => SameDict(r.LogicalCounts, ok[0].LogicalCounts)) && ok.All(r => r.DistributionMatch && r.HashMatch);
                var groupRec = new
                {
                    DatasetId = group.DatasetId, RunId = runId, Scale = group.Spec.RuntimeScale.ToString(), Complexity = group.Spec.Complexity.ToString(),
                    Distribution = group.Spec.Distribution.ToString(), Stores = records.Count, Verified = ok.Count, Consistent = consistent,
                    Hash = ok.FirstOrDefault()?.RestoredHash, LogicalCounts = ok.FirstOrDefault()?.LogicalCounts, Generate = genMem,
                    GenerateSeconds = gsw.Elapsed.TotalSeconds,
                };
                WriteJson(Path.Combine(reportRoot, "groups", group.DatasetId + ".json"), groupRec);
                if (group.Items.Count == 6)
                    Check($"{gl}: 여섯 조합 해시·모델별 논리 건수·분포 일치", consistent);
            }
        }
    }

    static void MarkNotRun(V2PlanItem item, string why)
    {
        if (LoadItem(item)?.Status == "Verified") return; // 요약에서 디스크의 파일 식별값을 다시 대조한다.
        var r = Base(item);
        r.Status = "NotRun"; r.Error = why;
        SaveItem(r);
    }

    static ItemRecord Base(V2PlanItem item) => new ItemRecord
    {
        Key = Key(item), DatasetId = item.DatasetId, EvidenceId = evidenceId, RunId = runId,
        DataSeed = item.Spec.DataSeed, Format = item.Format.ToString(), Shape = item.Shape.ToString(), Scale = item.Spec.RuntimeScale.ToString(),
        Complexity = item.Spec.Complexity.ToString(), Distribution = item.Spec.Distribution.ToString(), FinalPath = item.Directory, LogPath = runLogPath,
        SchemaVersion = CanonicalDataSet.SchemaVersion, GeneratorVersion = CanonicalDataGenerator.GeneratorVersion, HashFormatVersion = CanonicalStateHash.FormatVersion,
    };

    static void RecordInterruption(ItemRecord r, Exception ex)
    {
        bool oom = IsOutOfMemory(ex);
        r.Status = oom ? "Failed" : "Cancelled";
        r.Stage = (oom ? (ex as V2ArtifactException)?.Stage.ToString() : null) ?? r.Stage ?? "BeforeItem";
        r.Error = oom ? "OOM: " + ex.Message : "취소 요청으로 중단";
    }

    static void KeepEvidenceForSameFiles(ItemRecord r, ItemRecord previous)
    {
        if (r.Status != "Verified" || previous?.Status != "Verified" ||
            string.IsNullOrEmpty(r.DbSha256) || string.IsNullOrEmpty(r.ManifestSha256) ||
            r.DbSha256 != previous.DbSha256 || r.ManifestSha256 != previous.ManifestSha256 || r.Origin == "CreatedThisVerification")
            return;
        r.Origin ??= previous.Origin;
        r.FirstOrigin = previous.FirstOrigin ?? r.FirstOrigin;
        r.FirstRunId = previous.FirstRunId ?? r.FirstRunId;
        r.WriteMemory ??= previous.WriteMemory;
        r.Candidate ??= previous.Candidate;
        r.SourcePath ??= previous.SourcePath;
    }

    static void ProcessItem(ItemRecord r, V2PlanItem item, V2PlanGroup group, CanonicalGenerationResult canonical, string outputRoot,
        string candidateRoot, string measureRoot, MemorySampler sampler, bool measure, BatchCancellation cancellation,
        Action<V2PlanItem, V2BuildStage> onStage)
    {
        var prev = LoadItem(item);

        // 1) 현재 출력 루트가 비어 있으면 기존 발행 위치의 후보를 읽기 전용 검증 후 복사한다.
        bool imported = false;
        if (candidateRoot != null && !Directory.Exists(item.Directory) && !File.Exists(item.Directory))
        {
            string src = V2DatasetPath.ArtifactDirectory(candidateRoot, item.Format, item.Shape, item.Spec.RuntimeScale.ToString(), item.DatasetId);
            if (Directory.Exists(src))
            {
                r.Stage = "Candidate";
                r.Candidate = ImportCandidate(item, canonical, src, cancellation, out imported);
                r.SourcePath = src;
            }
        }

        // 2) Phase 3.6 실행기: 없음 → Build(Created), 정상 기존 → Reused, 충돌·검증 실패 → Conflict/Failed.
        bool writeSeen = false;
        MemorySegment writeMem = null;
        var sw = Stopwatch.StartNew();
        var sub = new V2Plan { OutputRoot = outputRoot, Seed = Seed, Groups = { new V2PlanGroup { Spec = group.Spec, DatasetId = group.DatasetId, Items = { item } } } };
        V2RunResult run;
        try
        {
            run = V2DatasetRunner.Run(sub, false, cancellation.Token, null, _ => canonical, (it, stage) =>
            {
                r.Stage = stage.ToString();
                onStage?.Invoke(it, stage);
                cancellation.Checkpoint();
                if (measure)
                {
                    if (stage == V2BuildStage.Write && !writeSeen) { writeSeen = true; sampler.Begin("Write", "main"); }
                    else if (stage == V2BuildStage.ReadBack && sampler.Active && writeSeen && writeMem == null) writeMem = sampler.End();
                }
            });
        }
        finally
        {
            if (measure && writeSeen && writeMem == null && sampler.Active) writeMem = sampler.End(false, "Write 구간이 ReadBack 전에 끝남");
            r.RunnerMs = sw.Elapsed.TotalMilliseconds;
            r.WriteMemory = writeMem;
        }
        var res = run.Items.Single();
        r.RunnerStatus = res.Status.ToString();
        if (IsOutOfMemory(res.Cause))
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(res.Cause).Throw();
        cancellation.Checkpoint();

        r.Origin = res.Status == V2ItemStatus.Created ? "CreatedThisVerification"
            : imported ? "ImportedFromCandidate" : res.Status == V2ItemStatus.Reused ? "ReusedInOutputRoot" : null;
        if (r.Origin != null) { r.FirstOrigin = r.Origin; r.FirstRunId = runId; }

        if (res.Status != V2ItemStatus.Created && res.Status != V2ItemStatus.Reused)
        {
            r.Status = res.Status.ToString(); r.Stage = res.Stage?.ToString(); r.Error = res.Message;
            return;
        }

        // 3) 별도 최종 재개방 검증 패스 (Build 직후 성공 표시나 입력 해시를 복사하지 않는다).
        FinalVerify(r, item, canonical, sampler, measure, cancellation);
        KeepEvidenceForSameFiles(r, prev);

        // 4) S100K 쓰기 증적이 없으면 별도 빈 측정 루트에서 같은 요청을 한 번 발행해 측정한다 (144개 집계에는 포함하지 않음).
        if (measure && r.Status == "Verified" && r.WriteMemory?.Complete != true)
            MeasureSeparately(r, item, canonical, measureRoot, sampler, cancellation);
    }

    static void VerifyOnlyItem(ItemRecord r, V2PlanItem item, CanonicalGenerationResult canonical, MemorySampler sampler,
        bool measure, BatchCancellation cancellation)
    {
        var prev = LoadItem(item);
        if (File.Exists(item.Directory)) { r.Status = "Conflict"; r.Stage = "Conflict"; r.Error = "파일이 최종 경로를 점유"; }
        else if (canonical == null || !Directory.Exists(item.Directory)) { r.Status = "Missing"; r.Error = "경로 없음"; }
        else
        {
            FinalVerify(r, item, canonical, sampler, measure, cancellation);
            KeepEvidenceForSameFiles(r, prev);
        }
    }

    static CandidateCheck ImportCandidate(V2PlanItem item, CanonicalGenerationResult canonical, string src, BatchCancellation cancellation, out bool imported)
    {
        imported = false;
        var c = new CandidateCheck { SourcePath = src };
        string db = null, mf = null;
        try
        {
            cancellation.Checkpoint();
            db = Directory.GetFiles(src, "*" + V2DatasetPath.DbExtension).SingleOrDefault();
            mf = Directory.GetFiles(src, "*" + V2DatasetPath.ManifestExtension).SingleOrDefault();
            if (db == null || mf == null) throw new InvalidOperationException("후보 DB 또는 Manifest 없음");
            c.DbSha256 = FileSha(db); c.ManifestSha256 = FileSha(mf);
            var a = V2DatasetBuilder.VerifyPublished(src, item.Format, item.Shape);
            cancellation.Checkpoint();
            string why = Compare(a, item, canonical);
            a = null;
            if (why != null) { c.Status = "Rejected"; c.Message = why; return c; }
        }
        catch (V2ArtifactException ex) when (!IsInterruption(ex)) { c.Status = "Rejected"; c.Stage = ex.Stage.ToString(); c.Message = ex.Message; return c; }
        catch (Exception ex) when (!IsInterruption(ex)) { c.Status = "Rejected"; c.Message = ex.GetType().Name + ": " + ex.Message; return c; }
        finally
        {
            if (db != null && c.DbSha256 != null)
                c.SourcePreserved = FileSha(db) == c.DbSha256 && FileSha(mf) == c.ManifestSha256;
        }

        // 같은 볼륨의 별도 staging에 DB·Manifest만 복사 → SHA-256 대조 → 목적지가 비어 있을 때만 최종 이름으로 이동.
        string parent = Path.GetDirectoryName(item.Directory);
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, V2DatasetPath.StagingPrefix + "import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            string cdb = Path.Combine(staging, Path.GetFileName(db)), cmf = Path.Combine(staging, Path.GetFileName(mf));
            File.Copy(db, cdb); File.Copy(mf, cmf);
            if (FileSha(cdb) != c.DbSha256 || FileSha(cmf) != c.ManifestSha256) throw new IOException("복사본 SHA-256이 원본과 다름");
            cancellation.Checkpoint();
            if (Directory.Exists(item.Directory) || File.Exists(item.Directory)) throw new IOException("가져오는 동안 최종 경로가 생김");
            Directory.Move(staging, item.Directory);
            imported = true;
            c.Status = "Imported";
        }
        catch (Exception ex) when (!IsInterruption(ex))
        {
            c.Status = "CopyFailed"; c.Message = ex.Message;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            c.SourcePreserved = FileSha(db) == c.DbSha256 && FileSha(mf) == c.ManifestSha256;
        }
        return c;
    }

    /// <summary>요청·버전·해시·모델별 논리 건수·분포를 새 Canonical과 대조. 다르면 사유, 같으면 null.</summary>
    static string Compare(V2Artifact a, V2PlanItem item, CanonicalGenerationResult canonical)
    {
        var m = a.Manifest; var want = canonical.Manifest;
        if (m.DatasetId != item.DatasetId || (m.DataSeed, m.RuntimeScale, m.RuntimeEntityCount, m.Complexity, m.MasterScale, m.DistributionProfile) !=
            (want.DataSeed, want.RuntimeScale, want.RuntimeEntityCount, want.Complexity, want.MasterScale, want.DistributionProfile))
            return "생성 요청 불일치";
        if (m.StorageSchemaVersion != V2DatasetBuilder.StorageSchemaVersion || m.SchemaVersion != want.SchemaVersion ||
            m.GeneratorVersion != want.GeneratorVersion || m.CanonicalHashFormatVersion != want.CanonicalHashFormatVersion)
            return "버전 불일치";
        if (a.RestoredHash != want.CanonicalStateHash || m.CanonicalStateHash != want.CanonicalStateHash) return "해시 불일치";
        var restored = CanonicalDataGenerator.CreateResult(a.Restored, item.Spec).Manifest;
        if (!SameDict(LogicalDict(restored.LogicalRecordCounts), LogicalDict(want.LogicalRecordCounts))) return "모델별 논리 건수 불일치";
        if (!JToken.DeepEquals(JToken.FromObject(restored.DistributionSummary), JToken.FromObject(want.DistributionSummary))) return "분포 불일치";
        return null;
    }

    static void FinalVerify(ItemRecord r, V2PlanItem item, CanonicalGenerationResult canonical, MemorySampler sampler,
        bool measure, BatchCancellation cancellation)
    {
        var want = canonical.Manifest;
        r.ExpectedHash = want.CanonicalStateHash;
        var sw = Stopwatch.StartNew();
        V2Artifact a = null;
        r.Stage = "FinalVerify";
        try
        {
            cancellation.Checkpoint();
            if (measure) sampler.Begin("FinalReopen", "main");
            bool readComplete = false;
            try
            {
                a = V2DatasetBuilder.VerifyPublished(item.Directory, item.Format, item.Shape);
                cancellation.Checkpoint();
                r.RestoredHash = a.RestoredHash;
                var restored = CanonicalDataGenerator.CreateResult(a.Restored, item.Spec).Manifest; // 복원 상태에서 다시 계산
                r.LogicalCounts = LogicalDict(restored.LogicalRecordCounts);
                r.LogicalMatch = SameDict(r.LogicalCounts, LogicalDict(want.LogicalRecordCounts));
                r.DistributionMatch = JToken.DeepEquals(JToken.FromObject(restored.DistributionSummary), JToken.FromObject(want.DistributionSummary));
                r.HashMatch = a.RestoredHash == want.CanonicalStateHash && restored.CanonicalStateHash == want.CanonicalStateHash && a.Manifest.CanonicalStateHash == want.CanonicalStateHash;
                cancellation.Checkpoint();
                readComplete = true;
            }
            finally
            {
                if (measure) r.FinalReopenMemory = sampler.End(readComplete);
            }
            var m = a.Manifest;
            a.Restored = null;
            r.ManifestHash = m.CanonicalStateHash;
            r.StorageSchemaVersion = m.StorageSchemaVersion;
            r.RequestMatch = m.DatasetId == item.DatasetId && (m.DataSeed, m.RuntimeScale, m.RuntimeEntityCount, m.Complexity, m.MasterScale, m.DistributionProfile) ==
                (want.DataSeed, want.RuntimeScale, want.RuntimeEntityCount, want.Complexity, want.MasterScale, want.DistributionProfile);
            r.VersionMatch = m.StorageSchemaVersion == V2DatasetBuilder.StorageSchemaVersion && m.SchemaVersion == want.SchemaVersion &&
                m.GeneratorVersion == want.GeneratorVersion && m.CanonicalHashFormatVersion == want.CanonicalHashFormatVersion;
            r.PhysicalCounts = m.PhysicalRecordCounts;
            r.PhysicalTotal = m.PhysicalRecordCounts.Values.Sum();
            r.PhysicalMatchesBuilder = SameDict(NewBuilder(item.Format, item.Shape).ExpectedPhysicalCounts(want.LogicalRecordCounts), m.PhysicalRecordCounts);
            r.DbBytes = new FileInfo(a.DbPath).Length;
            r.DbSha256 = FileSha(a.DbPath);
            r.ManifestSha256 = FileSha(a.ManifestPath);
            cancellation.Checkpoint();
            bool all = r.RequestMatch && r.VersionMatch && r.HashMatch && r.LogicalMatch && r.DistributionMatch && r.PhysicalMatchesBuilder && r.DbBytes == m.DataSourceSize;
            r.Status = all ? "Verified" : "Failed";
            if (!all) { r.Stage = "Compare"; r.Error = $"Request {r.RequestMatch}, Version {r.VersionMatch}, Hash {r.HashMatch}, Logical {r.LogicalMatch}, Distribution {r.DistributionMatch}, Physical {r.PhysicalMatchesBuilder}, Size {r.DbBytes == m.DataSourceSize}"; }
            else { r.Stage = null; r.Error = null; }
        }
        catch (V2ArtifactException ex) when (!IsInterruption(ex)) { r.Status = "Failed"; r.Stage = ex.Stage.ToString(); r.Error = ex.Message; }
        catch (Exception ex) when (!IsInterruption(ex)) { r.Status = "Failed"; r.Stage = "FinalVerify"; r.Error = ex.GetType().Name + ": " + ex.Message; }
        finally { r.FinalVerifyMs = sw.Elapsed.TotalMilliseconds; }
    }

    static void MeasureSeparately(ItemRecord r, V2PlanItem item, CanonicalGenerationResult canonical, string measureRoot,
        MemorySampler sampler, BatchCancellation cancellation)
    {
        if (measureRoot == null) { Log($"    {r.Key}: 쓰기 증적 없음, 측정 루트 미지정 — 메모리 측정 미완료"); return; }
        string root = Path.Combine(measureRoot, Guid.NewGuid().ToString("N").Substring(0, 12));
        string dir = V2DatasetPath.ArtifactDirectory(root, item.Format, item.Shape, item.Spec.RuntimeScale.ToString(), item.DatasetId);
        EnsureNoReparsePoints(dir);
        bool writeSeen = false;
        MemorySegment write = null;
        r.Stage = "Measurement";
        try
        {
            V2DatasetBuilder.Build(canonical, item.Spec, item.Format, item.Shape, root, cancellation.Token, stage =>
            {
                cancellation.Checkpoint();
                if (stage == V2BuildStage.Write && !writeSeen) { writeSeen = true; sampler.Begin("Write", "measurementRoot"); }
                else if (stage == V2BuildStage.ReadBack && writeSeen && write == null) write = sampler.End();
            });
            cancellation.Checkpoint();
            r.Stage = null;
            // 측정용 발행물은 144개 집계에 포함하지 않는다. 디스크 확보를 위해 측정 후 제거한다.
        }
        catch (Exception ex) when (!IsInterruption(ex))
        {
            Log($"    {r.Key}: 측정 루트 발행 실패 {ex.Message}");
        }
        finally
        {
            if (sampler.Active) write = sampler.End(false, "측정 중단");
            r.WriteMemory = write;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    static string Short(string s, int n = 160) => s == null ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…").Replace('\n', ' ');

    // ---------------- 요약 ----------------

    static ItemRecord CurrentEvidence(V2PlanItem item)
    {
        var r = LoadItem(item);
        if (r?.Status != "Verified" || r.RunId == runId) return r;
        string name = V2DatasetPath.FileBaseName(item.Spec.RuntimeScale.ToString(), item.Spec.Complexity.ToString(), item.Shape);
        try
        {
            string db = Path.Combine(item.Directory, name + V2DatasetPath.DbExtension);
            string manifest = Path.Combine(item.Directory, name + V2DatasetPath.ManifestExtension);
            if (new FileInfo(db).Length == r.DbBytes && FileSha(db) == r.DbSha256 && FileSha(manifest) == r.ManifestSha256)
                return r;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        r.Status = "Stale";
        r.Stage = "Files";
        r.Error = "이전 재개방 이후 DB 또는 Manifest가 바뀌었거나 읽을 수 없음";
        return r;
    }

    static void WriteSummary(V2Plan full)
    {
        var rows = full.Items.Select(i => (Item: i, Rec: CurrentEvidence(i))).ToList();
        var byKey = rows.ToDictionary(x => Key(x.Item), x => x.Rec);
        var byStatus = rows.GroupBy(x => x.Rec?.Status ?? "NotRun").ToDictionary(g => g.Key, g => g.Count());
        var verified = rows.Where(x => x.Rec?.Status == "Verified").ToList();
        var s100k = rows.Where(x => x.Item.Spec.RuntimeScale == DataScale.S100K).ToList();
        var memDone = s100k.Count(x => x.Rec?.Status == "Verified" && x.Rec.WriteMemory?.Complete == true && x.Rec.FinalReopenMemory?.Complete == true);
        var groups = full.Groups.Select(g =>
        {
            var recs = g.Items.Select(i => byKey[Key(i)]).ToList();
            bool ok = recs.All(x => x?.Status == "Verified") && recs.Select(x => x.RestoredHash).Distinct().Count() == 1 &&
                      recs.All(x => SameDict(x.LogicalCounts, recs[0].LogicalCounts) && x.DistributionMatch);
            return new { g.DatasetId, Scale = g.Spec.RuntimeScale.ToString(), Complexity = g.Spec.Complexity.ToString(), Distribution = g.Spec.Distribution.ToString(), Complete = ok, Hash = ok ? recs[0].RestoredHash : null };
        }).ToList();
        var summary = new
        {
            UpdatedUtc = DateTime.UtcNow.ToString("o"), EvidenceId = evidenceId, OutputRoot = full.OutputRoot,
            LastRunId = runId, Total = rows.Count, ByStatus = byStatus,
            Verified = verified.Count,
            Origins = verified.GroupBy(x => x.Rec.FirstOrigin ?? "-").ToDictionary(g => g.Key, g => g.Count()),
            DatasetIdsComplete = groups.Count(g => g.Complete), DatasetIds = groups.Count,
            S100KMemoryComplete = memDone, S100KTotal = s100k.Count,
            Remaining = rows.Where(x => x.Rec?.Status != "Verified").Select(x => new { Key = Key(x.Item), Status = x.Rec?.Status ?? "NotRun", x.Rec?.Stage, x.Rec?.Error }).ToList(),
            Groups = groups,
        };
        WriteJson(Path.Combine(reportRoot, "summary.json"), summary);

        var md = new StringBuilder();
        md.AppendLine($"# Phase 3.7 전수 검증 현황 ({summary.UpdatedUtc}, 마지막 실행 {runId})\n");
        md.AppendLine($"- 최종 재개방 Verified: **{verified.Count} / 144** — 상태별 {string.Join(", ", byStatus.Select(kv => kv.Key + " " + kv.Value))}");
        md.AppendLine($"- 발행 출처(최초): {string.Join(", ", summary.Origins.Select(kv => kv.Key + " " + kv.Value))}");
        md.AppendLine($"- DatasetId 완비·일치: {summary.DatasetIdsComplete} / 24, S100K 메모리 증적: {memDone} / 36\n");
        md.AppendLine("| Key | Status | Origin | Hash | 물리 | DB B | DB SHA-256 | Write WS max | Write Private max | Reopen WS max | Reopen Private max |");
        md.AppendLine("|---|---|---|---|--:|--:|---|--:|--:|--:|--:|");
        foreach (var (item, rec) in rows)
            md.AppendLine($"| {Key(item)} | {rec?.Status ?? "NotRun"} | {rec?.FirstOrigin} | {rec?.RestoredHash?.Substring(0, 12)} | {rec?.PhysicalTotal:N0} | {rec?.DbBytes:N0} | {rec?.DbSha256?.Substring(0, 12)} | " +
                          $"{rec?.WriteMemory?.WorkingSetMax:N0} | {rec?.WriteMemory?.PrivateMax:N0} | {rec?.FinalReopenMemory?.WorkingSetMax:N0} | {rec?.FinalReopenMemory?.PrivateMax:N0} |");
        WriteReport(Path.Combine(reportRoot, "summary.md"), md.ToString());
        Log($"[Phase3.7] 누적: Verified {verified.Count}/144, DatasetId 완비 {summary.DatasetIdsComplete}/24, S100K 메모리 {memDone}/36");
    }

    // ---------------- 배치 보호 회귀 ----------------

    static void RunRegressions(string outputRoot, string reportBase, JObject identity, MemorySampler sampler)
    {
        string fixture = Path.Combine(outputRoot, "r-" + runId.Substring(runId.Length - 6));
        string reports = Path.Combine(reportBase, "r-" + runId.Substring(runId.Length - 6));
        string savedRoot = reportRoot, savedId = evidenceId;
        JObject IdentityFor(string root)
        {
            var copy = (JObject)identity.DeepClone();
            copy["OutputRoot"] = root;
            return copy;
        }
        try
        {
            CheckProtectedLocations(fixture, reports);
            CheckInterruptedMatrix(Path.Combine(fixture, "cancel"), reports, IdentityFor, sampler, true);
            CheckInterruptedMatrix(Path.Combine(fixture, "oom"), reports, IdentityFor, sampler, false);

            var root = Path.Combine(fixture, "sample");
            var scope = IdentityFor(root);
            SetEvidenceScope(reports, scope);
            var plan = Filter(V2DatasetPlanner.All(root, Seed), new Dictionary<string, string>
            {
                ["Scales"] = "S100", ["Complexities"] = "C2_Mid", ["Distributions"] = "FixedV1",
            });
            using var cancellation = new BatchCancellation(Path.Combine(fixture, "sample.cancel"));
            RunMatrix(plan, null, null, false, sampler, cancellation);
            Check("S100/C2 여섯 파일의 신규 발행과 실제 재개방", plan.Items.All(i => LoadItem(i)?.FirstOrigin == "CreatedThisVerification"));
            RunMatrix(plan, null, null, false, sampler, cancellation);
            Check("같은 증적 범위의 실파일 재사용과 최초 발행 출처 보존", plan.Items.All(i =>
            {
                var r = LoadItem(i);
                return r?.Status == "Verified" && r.Origin == "ReusedInOutputRoot" && r.FirstOrigin == "CreatedThisVerification";
            }));
            RunRepresentative(root);

            var item = plan.Items.First();
            var published = LoadItem(item);
            published.WriteMemory = new MemorySegment { RunId = runId, Complete = true };
            var reopened = Base(item);
            reopened.Status = "Verified"; reopened.DbSha256 = published.DbSha256; reopened.ManifestSha256 = published.ManifestSha256;
            KeepEvidenceForSameFiles(reopened, published);
            Check("같은 SHA-256의 재개방에만 이전 쓰기 증적을 연결", reopened.WriteMemory == published.WriteMemory);
            reopened = Base(item);
            reopened.Status = "Verified"; reopened.DbSha256 = "different"; reopened.ManifestSha256 = published.ManifestSha256;
            KeepEvidenceForSameFiles(reopened, published);
            Check("DB SHA-256이 바뀌면 이전 쓰기 증적과 출처를 연결하지 않음", reopened.WriteMemory == null && reopened.FirstOrigin == null);

            string sampleReport = reportRoot;
            var differentRoot = Path.Combine(fixture, "other");
            var differentItem = V2DatasetPlanner.All(differentRoot, Seed).Items.Single(i => Key(i) == Key(item));
            SetEvidenceScope(reports, IdentityFor(differentRoot));
            Check("같은 보고 상위 경로에서 출력 경로별 증적 분리", reportRoot != sampleReport && LoadItem(differentItem) == null);
            WriteJson(ItemPath(Key(item)), published);
            Check("다른 출력 경로에서 복사한 항목 증적 거부", LoadItem(differentItem) == null);

            var differentEnvironment = (JObject)scope.DeepClone();
            differentEnvironment["Unity"] = scope["Unity"] + "-different";
            SetEvidenceScope(reports, differentEnvironment);
            Check("같은 출력에 대해 실행 환경별 증적 분리", reportRoot != sampleReport && LoadItem(item) == null);
            WriteJson(ItemPath(Key(item)), published);
            Check("다른 환경에서 복사한 항목 증적 거부", LoadItem(item) == null);

            SetEvidenceScope(reports, scope);
            Check("원래 출력과 환경으로 돌아왔을 때 같은 증적 접근", reportRoot == sampleReport && LoadItem(item)?.Status == "Verified");
            CheckStaleEvidence(item, published);
        }
        finally
        {
            reportRoot = savedRoot;
            evidenceId = savedId;
        }
    }

    static void CheckProtectedLocations(string fixture, string reports)
    {
        string streaming = Path.Combine(fixture, "StreamingAssets");
        string candidate = Path.Combine(fixture, "candidate");
        string output = Path.Combine(fixture, "allowed");
        Directory.CreateDirectory(streaming);
        Directory.CreateDirectory(candidate);
        string marker = Path.Combine(candidate, "original.db");
        File.WriteAllText(marker, "original");
        string sha = FileSha(marker);
        bool Reject(Action validate)
        {
            try { validate(); return false; }
            catch (ArgumentException) { return true; }
        }
        Check("프로젝트 StreamingAssets를 발행 출력으로 선택하면 차단", Reject(() => ValidateLocations(streaming, reports, null, null, true, streaming)));
        Check("정규화 후 기존 발행 후보 루트에 들어가는 출력 차단",
            Reject(() => ValidateLocations(Path.Combine(output, "..", "candidate", "child"), reports, candidate, null, true, streaming)));
        Check("V2 내부를 가리키는 상위 출력과 기존 후보 경로의 겹침 차단",
            Reject(() => ValidateLocations(output, reports, Path.Combine(output, "V2", "SQLite"), null, true, streaming)));
        Check("보고 경로나 별도 측정 루트를 통한 기존 발행 위치 쓰기 차단",
            Reject(() => ValidateLocations(output, Path.Combine(candidate, "report"), candidate, null, true, streaming)) &&
            Reject(() => ValidateLocations(output, reports, candidate, Path.Combine(streaming, "measure"), true, streaming)));
        Check("격리 프로젝트 밖 StreamingAssets 경로도 발행 출력으로 차단",
            Reject(() => ValidateLocations(Path.Combine(fixture, "external", "StreamingAssets"), reports, null, null, true, streaming)));
        ValidateLocations(output, reports, candidate, null, true, streaming);
        ValidateLocations(streaming, reports, streaming, null, false, streaming);
        Check("격리 출력과 기존 위치의 읽기 전용 검증 허용, 원본 바이트 보존", FileSha(marker) == sha &&
            Directory.GetFileSystemEntries(candidate).Length == 1 && !Directory.Exists(Path.Combine(streaming, "V2")));
    }

    static void CheckInterruptedMatrix(string root, string reports, Func<string, JObject> identityFor, MemorySampler sampler, bool cancel)
    {
        SetEvidenceScope(reports, identityFor(root));
        var plan = Filter(V2DatasetPlanner.All(root, Seed), new Dictionary<string, string>
        {
            ["Scales"] = "S100", ["Complexities"] = "C1_Low",
            ["Stores"] = "SQLite/Relational,SQLite/Document,SQLite/Sparse",
        });
        var items = plan.Items.ToArray();
        string flag = Path.Combine(reportRoot, "fixture.cancel");
        int previousPassed = passed, previousFailed = failed, observations = 0;
        string cause = cancel ? "취소" : "OOM";
        using var cancellation = new BatchCancellation(flag);
        try
        {
            Log($"[Phase3.7] 회귀 fixture {cause} 주입. 아래 중단 항목의 실패 표시는 예상 결과");
            RunMatrix(plan, null, null, false, sampler, cancellation, (item, stage) =>
            {
                if (item != items[1]) return;
                if (cancel && stage == V2BuildStage.Manifest) File.WriteAllText(flag, "");
                if (!cancel && stage == V2BuildStage.Write && ++observations == 2)
                    throw new OutOfMemoryException("회귀 fixture 저장 중 OOM");
            });
        }
        finally { passed = previousPassed; failed = previousFailed; }
        var interrupted = LoadItem(items[1]);
        Check($"{cause}: 현재 항목의 중단 원인과 단계 기록", cancel
            ? interrupted?.Status == "Cancelled" && interrupted.Stage == "Manifest"
            : interrupted?.Status == "Failed" && interrupted.Stage == "Write" && interrupted.Error.StartsWith("OOM:"));
        Check($"{cause}: 이후 항목과 다음 요청은 미실행, 중단한 파일과 staging은 없음",
            !Directory.Exists(items[1].Directory) &&
            items.Skip(2).All(i => LoadItem(i)?.Status == "NotRun" && !Directory.Exists(i.Directory)) &&
            !Directory.EnumerateDirectories(root, V2DatasetPath.StagingPrefix + "*", SearchOption.AllDirectories).Any());
        var previous = V2DatasetBuilder.VerifyPublished(items[0].Directory, items[0].Format, items[0].Shape);
        Check($"{cause}: 앞서 발행한 파일과 성공 기록 보존", LoadItem(items[0])?.RestoredHash == previous.RestoredHash);
        WriteSummary(plan);
    }

    static void CheckStaleEvidence(V2PlanItem item, ItemRecord published)
    {
        string savedRun = runId;
        string db = Directory.GetFiles(item.Directory, "*" + V2DatasetPath.DbExtension).Single();
        string temporary = db + ".fixture";
        File.Move(db, temporary);
        try
        {
            runId = savedRun + "-resume";
            Check("재개 시 파일이 사라진 이전 성공 기록을 완료에서 제외",
                CurrentEvidence(item)?.Status == "Stale" && LoadItem(item)?.Status == "Verified");
        }
        finally
        {
            File.Move(temporary, db);
            runId = savedRun;
        }
        Check("완료에서 제외한 테스트 후 실파일 SHA-256 복원", FileSha(db) == published.DbSha256);
    }

    // ---------------- 대표 상태 변경과 실패 복구 ----------------

    sealed class Target
    {
        public int EntityId, InstanceId, OldHp, NewHp, OldQty;
        public float OldX, NewX;
    }

    static void RunRepresentative(string outputRoot)
    {
        Log("[Phase3.7] 대표 상태 변경·강제 실패 롤백 (S100/C2/FixedV1, 여섯 조합 복제본)");
        var spec = new CanonicalDataSpec { RuntimeScale = DataScale.S100, Complexity = DataComplexity.C2_Mid, Distribution = DistributionProfile.FixedV1, DataSeed = Seed };
        var baseline = CanonicalDataGenerator.Generate(spec);
        var rt = baseline.DataSet.Runtime;
        var e = rt.Entities.Where(x => x.IsAlive && x.CurrentHp > 1 && rt.Transforms.Any(t => t.EntityId == x.EntityId) && rt.Inventory.Any(i => i.OwnerId == x.EntityId))
            .OrderBy(x => x.EntityId).First();
        var inv = rt.Inventory.Where(i => i.OwnerId == e.EntityId).OrderBy(i => i.InstanceId).First();
        var tf = rt.Transforms.Single(t => t.EntityId == e.EntityId);
        var target = new Target
        {
            EntityId = e.EntityId, InstanceId = inv.InstanceId, OldHp = e.CurrentHp, NewHp = e.CurrentHp - 1, OldQty = inv.Quantity,
            OldX = tf.PosX, NewX = tf.PosX == 321.5f ? 322.5f : 321.5f, // 정확히 표현 가능한 Single
        };
        int missingInstance = rt.Inventory.Max(i => i.InstanceId) + 1000;
        Log($"    대상 Entity {target.EntityId} HP {target.OldHp}→{target.NewHp}, PosX {target.OldX:R}→{target.NewX:R}, Instance {target.InstanceId} 수량 {target.OldQty}→{target.OldQty + 1}, 실패용 없는 Instance {missingInstance}");

        // 동일 변경을 적용한 Canonical 기준
        var changed = CanonicalDataGenerator.Generate(spec).DataSet;
        changed.Runtime.Entities.Single(x => x.EntityId == target.EntityId).CurrentHp = target.NewHp;
        changed.Runtime.Transforms.Single(x => x.EntityId == target.EntityId).PosX = target.NewX;
        changed.Runtime.Inventory.Single(x => x.InstanceId == target.InstanceId).Quantity = target.OldQty + 1;
        Check("변경 기준 Canonical 검증 이슈 없음", CanonicalStateValidator.Validate(changed).Count == 0);
        string changedHash = CanonicalStateHash.Compute(changed);
        var countsRef = LogicalDict(baseline.Manifest.LogicalRecordCounts);
        string baseHash = baseline.Manifest.CanonicalStateHash;

        var results = new List<object>();
        string tmp = Path.Combine(Path.GetTempPath(), "SME37R_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        try
        {
            foreach (var (format, shape) in V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All).OrderBy(s => (int)s.Format).ThenBy(s => (int)s.Shape))
            {
                string label = $"{format}×{shape}";
                string src = V2DatasetPath.ArtifactDirectory(outputRoot, format, shape, "S100", baseline.Manifest.DatasetId);
                if (!Directory.Exists(src)) { Check($"{label}: 원본 S100/C2/FixedV1 발행물 존재", false, src); continue; }
                string srcDb = Directory.GetFiles(src, "*" + V2DatasetPath.DbExtension).Single(), srcMf = Directory.GetFiles(src, "*" + V2DatasetPath.ManifestExtension).Single();
                string dbSha = FileSha(srcDb), mfSha = FileSha(srcMf);
                var builder = NewBuilder(format, shape);

                // 성공 경로
                string okDb = CopyDb(tmp, label + "_ok", srcDb);
                string okInTx = null, okErr = null;
                try { okInTx = Mutate(format, shape, okDb, target, null); } catch (Exception ex) { okErr = ex.ToString(); }
                var okCheck = Reopen(builder, okDb, target, true, changedHash, countsRef);
                Check($"{label}: HP·PosX·수량 변경 커밋 후 재개방 — 값·키·검증기·해시 {changedHash.Substring(0, 12)}…·모델별 건수 일치",
                    okErr == null && okCheck.Ok, okErr ?? okCheck.Detail);

                // 강제 실패 → 롤백
                string failDb = CopyDb(tmp, label + "_fail", srcDb);
                string failInTx = null, failErr = null;
                bool threw = false;
                try { failInTx = Mutate(format, shape, failDb, target, missingInstance); }
                catch (RollbackException ex) { threw = true; failInTx = ex.InTransaction; }
                catch (Exception ex) { failErr = ex.ToString(); }
                var failCheck = Reopen(builder, failDb, target, false, baseHash, countsRef);
                Check($"{label}: 트랜잭션 안 HP·PosX 적용 확인 → 없는 Instance로 실패 → 롤백 후 재개방 초기 상태·해시 일치",
                    failErr == null && threw && failInTx == "applied" && failCheck.Ok, failErr ?? $"threw {threw}, inTx {failInTx}, {failCheck.Detail}");

                bool preserved = FileSha(srcDb) == dbSha && FileSha(srcMf) == mfSha && Directory.GetFileSystemEntries(src).Length == 2;
                bool stillValid = true;
                try { V2DatasetBuilder.VerifyPublished(src, format, shape); } catch { stillValid = false; }
                Check($"{label}: 원본 DB·Manifest SHA-256 보존·원본 재검증 통과", preserved && stillValid);
                results.Add(new
                {
                    Store = label, SourceDirectory = src, SourceDbSha256 = dbSha, SourceManifestSha256 = mfSha, SourcePreserved = preserved,
                    Success = new { Committed = okErr == null, okCheck.Ok, okCheck.Detail, ExpectedHash = changedHash, okCheck.Hash },
                    Failure = new { Threw = threw, InTransaction = failInTx, failCheck.Ok, failCheck.Detail, ExpectedHash = baseHash, failCheck.Hash },
                });
            }
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception ex) { Log("    임시 정리 실패: " + ex.Message); }
        }
        WriteJson(Path.Combine(reportRoot, "representative.json"), new { RunId = runId, Target = target, MissingInstance = missingInstance, BaseHash = baseHash, ChangedHash = changedHash, Results = results });
    }

    sealed class RollbackException : Exception
    {
        public readonly string InTransaction;
        public RollbackException(string inTx, string message) : base(message) { InTransaction = inTx; }
    }

    static string CopyDb(string tmp, string name, string srcDb)
    {
        string dir = Path.Combine(tmp, name.Replace('×', '_'));
        Directory.CreateDirectory(dir);
        string dst = Path.Combine(dir, Path.GetFileName(srcDb));
        File.Copy(srcDb, dst);
        return dst;
    }

    /// <summary>한 트랜잭션에서 HP·PosX·수량을 변경한다. failInstance가 있으면 HP·PosX 적용 확인 후 없는 Instance 갱신으로 실패시키고 롤백한다.</summary>
    static string Mutate(V2StorageFormat format, DataShape shape, string dbPath, Target t, int? failInstance)
    {
        int instance = failInstance ?? t.InstanceId;
        if (format == V2StorageFormat.SQLite)
        {
            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadWrite))
            {
                db.Execute("PRAGMA foreign_keys = ON");
                if (db.ExecuteScalar<long>("PRAGMA foreign_keys") != 1) throw new InvalidOperationException("FK 비활성");
                db.BeginTransaction();
                try
                {
                    string inTx;
                    if (shape == DataShape.Document)
                    {
                        const string sel = "SELECT payload FROM v2_entities WHERE entity_id = ?";
                        if (db.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE entity_id = ?", t.EntityId) != 1) throw new InvalidOperationException("Entity 문서 없음");
                        int n = db.Execute("UPDATE v2_entities SET payload = json_set(payload, '$.stats.current_hp', ?, '$.transform.pos_x', ?) WHERE entity_id = ?",
                            t.NewHp, (double)t.NewX, t.EntityId);
                        if (n != 1) throw new InvalidOperationException($"HP·좌표 갱신 {n}건");
                        long hp = db.ExecuteScalar<long>("SELECT json_extract(payload, '$.stats.current_hp') FROM v2_entities WHERE entity_id = ?", t.EntityId);
                        double x = db.ExecuteScalar<double>("SELECT json_extract(payload, '$.transform.pos_x') FROM v2_entities WHERE entity_id = ?", t.EntityId);
                        inTx = hp == t.NewHp && x == t.NewX ? "applied" : $"hp {hp}, x {x}";
                        // 배열 위치 + 1 (없으면 0)
                        long idx1 = db.ExecuteScalar<long>("SELECT coalesce((SELECT key + 1 FROM json_each((" + sel + "), '$.inventory') WHERE json_extract(value, '$.instance_id') = ?), 0)", t.EntityId, instance);
                        int q = 0;
                        if (idx1 > 0)
                        {
                            string path = $"$.inventory[{idx1 - 1}].quantity";
                            q = db.Execute($"UPDATE v2_entities SET payload = json_set(payload, '{path}', json_extract(payload, '{path}') + 1) WHERE entity_id = ?", t.EntityId);
                        }
                        if (q != 1) throw new RollbackException(inTx, $"수량 갱신 {q}건 (기대 1)");
                    }
                    else
                    {
                        int a = db.Execute("UPDATE v2_entity_state SET current_hp = ? WHERE entity_id = ?", t.NewHp, t.EntityId);
                        int b = db.Execute("UPDATE v2_transform_state SET pos_x = ? WHERE entity_id = ?", (double)t.NewX, t.EntityId);
                        if (a != 1 || b != 1) throw new InvalidOperationException($"HP {a}건, 좌표 {b}건");
                        long hp = db.ExecuteScalar<long>("SELECT current_hp FROM v2_entity_state WHERE entity_id = ?", t.EntityId);
                        double x = db.ExecuteScalar<double>("SELECT pos_x FROM v2_transform_state WHERE entity_id = ?", t.EntityId);
                        inTx = hp == t.NewHp && x == t.NewX ? "applied" : $"hp {hp}, x {x}";
                        int q = db.Execute("UPDATE v2_inventory_entry SET quantity = quantity + 1 WHERE instance_id = ? AND owner_id = ?", instance, t.EntityId);
                        if (q != 1) throw new RollbackException(inTx, $"수량 갱신 {q}건 (기대 1)");
                    }
                    db.Commit();
                    return inTx;
                }
                catch
                {
                    db.Rollback();
                    throw;
                }
            }
        }

        string log = Path.Combine(Path.GetDirectoryName(dbPath), Path.GetFileNameWithoutExtension(dbPath) + "-log" + Path.GetExtension(dbPath));
        try
        {
            using (var db = new LiteDatabase(new ConnectionString { Filename = dbPath, Connection = ConnectionType.Direct }))
            {
                if (!db.BeginTrans()) throw new InvalidOperationException("트랜잭션 시작 실패");
                try
                {
                    string inTx;
                    if (shape == DataShape.Document)
                    {
                        var coll = db.GetCollection(DocumentMapper.EntitiesCollection);
                        var d = coll.FindById(new BsonValue(t.EntityId)) ?? throw new InvalidOperationException("Entity 문서 없음");
                        d["stats"].AsDocument["current_hp"] = new BsonValue(t.NewHp);
                        d["transform"].AsDocument["pos_x"] = new BsonValue((double)t.NewX);
                        if (!coll.Update(d)) throw new InvalidOperationException("Entity 문서 갱신 실패");
                        var check = coll.FindById(new BsonValue(t.EntityId));
                        inTx = check["stats"]["current_hp"].AsInt32 == t.NewHp && check["transform"]["pos_x"].AsDouble == t.NewX ? "applied" : "not applied";
                        var entry = check["inventory"].AsArray.Select(v => v.AsDocument).FirstOrDefault(v => v["instance_id"].AsInt32 == instance);
                        int q = 0;
                        if (entry != null)
                        {
                            entry["quantity"] = new BsonValue(entry["quantity"].AsInt32 + 1);
                            q = coll.Update(check) ? 1 : 0;
                        }
                        if (q != 1) throw new RollbackException(inTx, $"수량 갱신 {q}건 (기대 1)");
                    }
                    else
                    {
                        var es = db.GetCollection("v2_entity_state");
                        var ts = db.GetCollection("v2_transform_state");
                        var iv = db.GetCollection("v2_inventory_entry");
                        var e = es.FindById(new BsonValue(t.EntityId)) ?? throw new InvalidOperationException("Entity 문서 없음");
                        var tf = ts.FindById(new BsonValue(t.EntityId)) ?? throw new InvalidOperationException("Transform 문서 없음");
                        e["current_hp"] = new BsonValue(t.NewHp);
                        tf["pos_x"] = new BsonValue((double)t.NewX);
                        if (!es.Update(e) || !ts.Update(tf)) throw new InvalidOperationException("HP·좌표 갱신 실패");
                        inTx = es.FindById(new BsonValue(t.EntityId))["current_hp"].AsInt32 == t.NewHp && ts.FindById(new BsonValue(t.EntityId))["pos_x"].AsDouble == t.NewX ? "applied" : "not applied";
                        var entry = iv.FindById(new BsonValue(instance));
                        int q = 0;
                        if (entry != null && entry["owner_id"].AsInt32 == t.EntityId)
                        {
                            entry["quantity"] = new BsonValue(entry["quantity"].AsInt32 + 1);
                            q = iv.Update(entry) ? 1 : 0;
                        }
                        if (q != 1) throw new RollbackException(inTx, $"수량 갱신 {q}건 (기대 1)");
                    }
                    if (!db.Commit()) throw new InvalidOperationException("커밋 실패");
                    db.Checkpoint();
                    return inTx;
                }
                catch
                {
                    db.Rollback();
                    throw;
                }
            }
        }
        finally
        {
            if (File.Exists(log)) throw new InvalidOperationException("LiteDB 로그 파일이 남음: " + log);
        }
    }

    sealed class ReopenCheck { public bool Ok; public string Detail, Hash; }

    /// <summary>엔진별 읽기 경로로 새 연결 재개방 → 검증기·세 값·모델별 건수·해시 대조.</summary>
    static ReopenCheck Reopen(IV2FormatBuilder builder, string dbPath, Target t, bool changed, string expectHash, Dictionary<string, long> counts)
    {
        try
        {
            var rb = builder.Read(dbPath);
            var data = rb.Data;
            var issues = CanonicalStateValidator.Validate(data);
            var e = data.Runtime.Entities.Single(x => x.EntityId == t.EntityId);
            var tf = data.Runtime.Transforms.Single(x => x.EntityId == t.EntityId);
            var inv = data.Runtime.Inventory.Single(x => x.InstanceId == t.InstanceId);
            bool values = changed
                ? e.CurrentHp == t.NewHp && tf.PosX == t.NewX && inv.Quantity == t.OldQty + 1 && inv.OwnerId == t.EntityId
                : e.CurrentHp == t.OldHp && tf.PosX == t.OldX && inv.Quantity == t.OldQty && inv.OwnerId == t.EntityId;
            string hash = CanonicalStateHash.Compute(data);
            bool c = SameDict(LogicalDict(CanonicalDataGenerator.CountRecords(data)), counts);
            bool ok = issues.Count == 0 && values && hash == expectHash && c;
            return new ReopenCheck
            {
                Ok = ok, Hash = hash,
                Detail = $"검증 이슈 {issues.Count}, HP {e.CurrentHp}, PosX {tf.PosX:R}, 수량 {inv.Quantity}, 건수 {c}, 해시 {hash.Substring(0, 12)}… (기대 {expectHash.Substring(0, 12)}…)",
            };
        }
        catch (Exception ex) { return new ReopenCheck { Ok = false, Detail = ex.GetType().Name + ": " + ex.Message }; }
    }
}
