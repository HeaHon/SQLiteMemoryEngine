using System;
using Cysharp.Threading.Tasks;
using System.Diagnostics;
using System.Threading;

public interface IDataLoader<T>
{
    string FormatName { get; }
    T LoadData(string filePath);
}

public struct BenchmarkResult
{
    public string FormatName;
    public double ExecutionTimeMs;
    // 기존 표시와의 호환성을 위해 유지: GC 이후에도 남아 있는 관리 힙 변화량.
    public long AllocatedMemoryBytes;
    public long TotalAllocatedBytes;
    public long RetainedMemoryBytes;
    public bool AllocationMeasurementSupported;
    public string AllocationMeasurementNote;
    public int CollectionCount;
    public int Gen0CollectionCount;
    public int Gen1CollectionCount;
    public int Gen2CollectionCount;
    public object CustomData { get; set; }
}

public struct BenchmarkQueryStats
{
    public string FormatName;
    public int Iterations;
    public int RowCount;
    public string ErrorMessage;
    public double AvgMs;
    public double MedianMs;
    public double MinMs;
    public double MaxMs;
    public double P95Ms;
    public double P99Ms;
    public long AllocBytesPerOp;
    public long TotalAllocatedBytes;
    public bool AllocationMeasurementSupported;
    public string AllocationMeasurementNote;
    public int Gen0GcCount;
    public int Gen1GcCount;
    public int Gen2GcCount;
    public int TotalGcCount;
    public bool IsSuccess;
    public bool IsCanceled;
}

public enum BenchmarkProgressStage
{
    Verification,
    Preparing,
    Warmup,
    Measurement,
    Finalizing,
    Completed,
    Canceled,
    Failed
}

public readonly struct BenchmarkProgress
{
    public readonly BenchmarkProgressStage Stage;
    public readonly int Current;
    public readonly int Total;

    public BenchmarkProgress(BenchmarkProgressStage stage, int current, int total)
    {
        Stage = stage;
        Current = current;
        Total = total;
    }
}

/// <summary>
/// 백그라운드 측정 스레드에서 진행률을 발행하고,
/// UniTask PlayerLoop를 통해 Unity 메인 스레드 이벤트로 전달하는 진행률 채널입니다.
/// </summary>
public sealed class ThreadSafeBenchmarkProgress : IProgress<BenchmarkProgress>
{
    private const int ProgressBufferSize = 128;
    private readonly Action dispatchCallback;
    private readonly BenchmarkProgress[] progressBuffer;
    private int stage;
    private int current;
    private int total;
    private int revision;
    private int writeIndex;
    private int readIndex;

    public string EngineName { get; }
    public int EngineIndex { get; }
    public int EngineCount { get; }
    public event Action<ThreadSafeBenchmarkProgress, BenchmarkProgress> ProgressChanged;

    public ThreadSafeBenchmarkProgress(string engineName, int engineIndex, int engineCount)
    {
        EngineName = engineName ?? "Unknown";
        EngineIndex = Math.Max(1, engineIndex);
        EngineCount = Math.Max(1, engineCount);
        progressBuffer = new BenchmarkProgress[ProgressBufferSize];
        dispatchCallback = DispatchNextProgress;
    }

    public void Report(BenchmarkProgress value)
    {
        Volatile.Write(ref stage, (int)value.Stage);
        Volatile.Write(ref current, value.Current);
        Volatile.Write(ref total, value.Total);
        Interlocked.Increment(ref revision);

        if (PlayerLoopHelper.IsMainThread)
        {
            ProgressChanged?.Invoke(this, value);
        }
        else
        {
            int write = Volatile.Read(ref writeIndex);
            int nextWrite = (write + 1) % ProgressBufferSize;
            int read = Volatile.Read(ref readIndex);
            if (nextWrite == read)
            {
                Volatile.Write(ref readIndex, (read + 1) % ProgressBufferSize);
            }

            progressBuffer[write] = value;
            Volatile.Write(ref writeIndex, nextWrite);
            UniTask.Post(dispatchCallback);
        }
    }

    private void DispatchNextProgress()
    {
        int read = Volatile.Read(ref readIndex);
        int write = Volatile.Read(ref writeIndex);
        if (read == write) return;

        BenchmarkProgress value = progressBuffer[read];
        Volatile.Write(ref readIndex, (read + 1) % ProgressBufferSize);
        ProgressChanged?.Invoke(this, value);
    }

    public bool TryRead(out BenchmarkProgress value, out int currentRevision)
    {
        currentRevision = Volatile.Read(ref revision);
        if (currentRevision <= 0)
        {
            value = default;
            return false;
        }

        value = new BenchmarkProgress(
            (BenchmarkProgressStage)Volatile.Read(ref stage),
            Volatile.Read(ref current),
            Volatile.Read(ref total));
        return true;
    }
}

public static class BenchmarkRunner
{
    private static bool? threadAllocationCounterSupported;

    private static bool EnsureThreadAllocationCounterSupport(out string note)
    {
        if (threadAllocationCounterSupported.HasValue)
        {
            note = threadAllocationCounterSupported.Value
                ? "GC.GetAllocatedBytesForCurrentThread 사용 가능"
                : "GC.GetAllocatedBytesForCurrentThread가 런타임에서 유효한 증가량을 반환하지 않음";
            return threadAllocationCounterSupported.Value;
        }

        try
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            byte[] probe = new byte[4096];
            GC.KeepAlive(probe);
            long after = GC.GetAllocatedBytesForCurrentThread();
            threadAllocationCounterSupported = after > before;
        }
        catch (Exception ex)
        {
            threadAllocationCounterSupported = false;
            note = $"할당량 카운터 호출 실패: {ex.GetType().Name}";
            return false;
        }

        note = threadAllocationCounterSupported.Value
            ? "GC.GetAllocatedBytesForCurrentThread 사용 가능"
            : "GC.GetAllocatedBytesForCurrentThread가 런타임에서 유효한 증가량을 반환하지 않음";
        return threadAllocationCounterSupported.Value;
    }

    private static bool TryGetThreadAllocatedBytes(out long bytes)
    {
        try
        {
            bytes = GC.GetAllocatedBytesForCurrentThread();
            return true;
        }
        catch
        {
            bytes = 0;
            return false;
        }
    }

    public static BenchmarkResult Measure<T>(IDataLoader<T> loader, string filePath)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long memoryBefore = GC.GetTotalMemory(true);
        bool allocationSupported = EnsureThreadAllocationCounterSupport(out string allocationNote);
        long allocatedBefore = 0;
        bool allocationBeforeRead = allocationSupported && TryGetThreadAllocatedBytes(out allocatedBefore);
        int gcBefore0 = GC.CollectionCount(0);
        int gcBefore1 = GC.CollectionCount(1);
        int gcBefore2 = GC.CollectionCount(2);

        Stopwatch sw = Stopwatch.StartNew();
        T data = loader.LoadData(filePath);
        sw.Stop();

        if (data == null)
        {
            return new BenchmarkResult
            {
                FormatName = $"{loader.FormatName} (FAILED)",
                ExecutionTimeMs = 0,
                AllocatedMemoryBytes = 0,
                AllocationMeasurementSupported = allocationBeforeRead,
                AllocationMeasurementNote = allocationNote,
                CollectionCount = 0
            };
        }

        long memoryAfter = GC.GetTotalMemory(false);
        long allocatedAfter = 0;
        bool allocationAfterRead = allocationBeforeRead && TryGetThreadAllocatedBytes(out allocatedAfter);
        int gcAfter0 = GC.CollectionCount(0);
        int gcAfter1 = GC.CollectionCount(1);
        int gcAfter2 = GC.CollectionCount(2);
        long retainedMemory = Math.Max(0, memoryAfter - memoryBefore);
        int gen0 = Math.Max(0, gcAfter0 - gcBefore0);
        int gen1 = Math.Max(0, gcAfter1 - gcBefore1);
        int gen2 = Math.Max(0, gcAfter2 - gcBefore2);

        return new BenchmarkResult
        {
            FormatName = loader.FormatName,
            ExecutionTimeMs = sw.Elapsed.TotalMilliseconds,
            AllocatedMemoryBytes = retainedMemory,
            TotalAllocatedBytes = allocationAfterRead ? Math.Max(0, allocatedAfter - allocatedBefore) : -1,
            RetainedMemoryBytes = retainedMemory,
            AllocationMeasurementSupported = allocationAfterRead,
            AllocationMeasurementNote = allocationAfterRead
                ? allocationNote
                : "측정 전후 할당량 카운터를 읽지 못함",
            CollectionCount = gen0 + gen1 + gen2,
            Gen0CollectionCount = gen0,
            Gen1CollectionCount = gen1,
            Gen2CollectionCount = gen2
        };
    }

    public static BenchmarkResult MeasureWithData<T>(IDataLoader<T> loader, string filePath, out T outputData)
    {
        var result = new BenchmarkResult { FormatName = loader.FormatName };

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        long memBefore = GC.GetTotalMemory(true);
        bool allocationSupported = EnsureThreadAllocationCounterSupport(out string allocationNote);
        long allocatedBefore = 0;
        bool allocationBeforeRead = allocationSupported && TryGetThreadAllocatedBytes(out allocatedBefore);
        int gcBefore0 = GC.CollectionCount(0);
        int gcBefore1 = GC.CollectionCount(1);
        int gcBefore2 = GC.CollectionCount(2);

        var stopwatch = Stopwatch.StartNew();
        T data = default;
        try
        {
            data = loader.LoadData(filePath);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.FormatName = $"{loader.FormatName} (FAILED: {ex.Message})";
            outputData = default;
            return result;
        }
        stopwatch.Stop();

        long memAfter = GC.GetTotalMemory(false);
        long allocatedAfter = 0;
        bool allocationAfterRead = allocationBeforeRead && TryGetThreadAllocatedBytes(out allocatedAfter);
        int gcAfter0 = GC.CollectionCount(0);
        int gcAfter1 = GC.CollectionCount(1);
        int gcAfter2 = GC.CollectionCount(2);

        result.ExecutionTimeMs = stopwatch.Elapsed.TotalMilliseconds;
        result.RetainedMemoryBytes = Math.Max(0, memAfter - memBefore);
        result.AllocatedMemoryBytes = result.RetainedMemoryBytes;
        result.TotalAllocatedBytes = allocationAfterRead ? Math.Max(0, allocatedAfter - allocatedBefore) : -1;
        result.AllocationMeasurementSupported = allocationAfterRead;
        result.AllocationMeasurementNote = allocationAfterRead
            ? allocationNote
            : "측정 전후 할당량 카운터를 읽지 못함";
        result.Gen0CollectionCount = Math.Max(0, gcAfter0 - gcBefore0);
        result.Gen1CollectionCount = Math.Max(0, gcAfter1 - gcBefore1);
        result.Gen2CollectionCount = Math.Max(0, gcAfter2 - gcBefore2);
        result.CollectionCount = result.Gen0CollectionCount + result.Gen1CollectionCount + result.Gen2CollectionCount;

        outputData = data;
        return result;
    }

    public static BenchmarkQueryStats MeasureQuerySession(
        IQueryBenchmarkSession session,
        QuerySpec query,
        int warmupIterations = 5,
        int measureIterations = 100,
        CancellationToken cancellationToken = default,
        IProgress<BenchmarkProgress> progress = null,
        Action<QueryResult> validateResult = null)
    {
        var stats = new BenchmarkQueryStats
        {
            FormatName = session?.FormatName ?? "Unknown",
            Iterations = measureIterations,
            IsSuccess = true
        };

        try
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (warmupIterations < 0) throw new ArgumentOutOfRangeException(nameof(warmupIterations));
            if (measureIterations <= 0) throw new ArgumentOutOfRangeException(nameof(measureIterations));
            if (validateResult != null) stats.Iterations = 0;

            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Preparing, 0, 1));
            session.Prepare(query);
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Preparing, 1, 1));

            // Warmup (JIT + 페이지 캐시 예열)
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Warmup, 0, warmupIterations));
            for (int i = 0; i < warmupIterations; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                QueryResult warmupResult = session.ExecuteForMeasurement(query);
                if (warmupResult == null || !warmupResult.IsSuccess)
                {
                    throw new InvalidOperationException(warmupResult?.ErrorMessage ?? "Warmup 쿼리 실행에 실패했습니다.");
                }
                validateResult?.Invoke(warmupResult);
                progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Warmup, i + 1, warmupIterations));
            }
            if (warmupIterations == 0)
            {
                progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Warmup, 1, 1));
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            bool allocationSupported = EnsureThreadAllocationCounterSupport(out string allocationNote);
            stats.AllocationMeasurementSupported = allocationSupported;
            stats.AllocationMeasurementNote = allocationNote;

            double[] samples = new double[measureIterations];
            int gcBefore0 = GC.CollectionCount(0);
            int gcBefore1 = GC.CollectionCount(1);
            int gcBefore2 = GC.CollectionCount(2);
            bool allocationReadAll = allocationSupported;
            long allocatedSum = 0;

            int lastRowCount = 0;
            int measuredGc0 = 0, measuredGc1 = 0, measuredGc2 = 0;
            QueryResult lastResult = null;
            var sw = new Stopwatch();
            int progressStep = Math.Max(1, measureIterations / 20);
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Measurement, 0, measureIterations));

            for (int i = 0; i < measureIterations; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int opGc0 = validateResult == null ? 0 : GC.CollectionCount(0);
                int opGc1 = validateResult == null ? 0 : GC.CollectionCount(1);
                int opGc2 = validateResult == null ? 0 : GC.CollectionCount(2);
                long operationAllocatedBefore = 0;
                bool operationAllocationBeforeRead = allocationReadAll && TryGetThreadAllocatedBytes(out operationAllocatedBefore);
                sw.Restart();
                lastResult = session.ExecuteForMeasurement(query);
                sw.Stop();
                if (lastResult == null || !lastResult.IsSuccess)
                {
                    throw new InvalidOperationException(lastResult?.ErrorMessage ?? "측정 쿼리 실행에 실패했습니다.");
                }
                lastRowCount = lastResult.Rows.Count;
                samples[i] = sw.Elapsed.TotalMilliseconds;

                long operationAllocatedAfter = 0;
                bool operationAllocationAfterRead = operationAllocationBeforeRead && TryGetThreadAllocatedBytes(out operationAllocatedAfter);
                if (operationAllocationAfterRead)
                {
                    allocatedSum += Math.Max(0, operationAllocatedAfter - operationAllocatedBefore);
                }
                else
                {
                    allocationReadAll = false;
                }

                // Optional verification runs after timing/allocation capture. Only actual query GC is counted.
                if (validateResult != null)
                {
                    measuredGc0 += GC.CollectionCount(0) - opGc0;
                    measuredGc1 += GC.CollectionCount(1) - opGc1;
                    measuredGc2 += GC.CollectionCount(2) - opGc2;
                    validateResult(lastResult);
                    stats.Iterations = i + 1;
                }

                if ((i + 1) % progressStep == 0 || i + 1 == measureIterations)
                {
                    progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Measurement, i + 1, measureIterations));
                }
            }

            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Finalizing, 0, 1));
            int gcAfter0 = GC.CollectionCount(0);
            int gcAfter1 = GC.CollectionCount(1);
            int gcAfter2 = GC.CollectionCount(2);

            Array.Sort(samples);
            double sum = 0;
            for (int i = 0; i < measureIterations; i++) sum += samples[i];

            int medianIndex = PercentileIndex(measureIterations, 0.50);
            int p95Index = PercentileIndex(measureIterations, 0.95);
            int p99Index = PercentileIndex(measureIterations, 0.99);

            stats.RowCount = lastRowCount;
            stats.AvgMs = sum / measureIterations;
            stats.MedianMs = samples[medianIndex];
            stats.MinMs = samples[0];
            stats.MaxMs = samples[measureIterations - 1];
            stats.P95Ms = samples[p95Index];
            stats.P99Ms = samples[p99Index];
            stats.AllocationMeasurementSupported = allocationReadAll;
            stats.AllocationMeasurementNote = allocationReadAll
                ? allocationNote
                : "측정 전후 할당량 카운터를 읽지 못함";
            stats.AllocBytesPerOp = allocationReadAll
                ? Math.Max(0, allocatedSum / measureIterations)
                : -1;
            stats.TotalAllocatedBytes = allocationReadAll
                ? Math.Max(0, allocatedSum)
                : -1;
            stats.Gen0GcCount = validateResult == null ? Math.Max(0, gcAfter0 - gcBefore0) : measuredGc0;
            stats.Gen1GcCount = validateResult == null ? Math.Max(0, gcAfter1 - gcBefore1) : measuredGc1;
            stats.Gen2GcCount = validateResult == null ? Math.Max(0, gcAfter2 - gcBefore2) : measuredGc2;
            stats.TotalGcCount = stats.Gen0GcCount + stats.Gen1GcCount + stats.Gen2GcCount;
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Finalizing, 1, 1));
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Completed, 1, 1));
        }
        catch (OperationCanceledException)
        {
            stats.IsSuccess = false;
            stats.IsCanceled = true;
            stats.ErrorMessage = "쿼리 측정이 취소되었거나 제한 시간을 초과했습니다.";
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Canceled, 0, 1));
        }
        catch (Exception ex)
        {
            stats.IsSuccess = false;
            stats.ErrorMessage = ex.Message;
            progress?.Report(new BenchmarkProgress(BenchmarkProgressStage.Failed, 0, 1));
        }

        return stats;
    }

    private static int PercentileIndex(int sampleCount, double percentile)
    {
        if (sampleCount <= 1) return 0;
        int index = (int)Math.Ceiling(sampleCount * percentile) - 1;
        return Math.Max(0, Math.Min(sampleCount - 1, index));
    }
}
