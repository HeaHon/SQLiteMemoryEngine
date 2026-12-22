using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using Newtonsoft.Json;

[Serializable]
public sealed class BenchmarkQueryLogEntry
{
    public string SchemaVersion { get; set; } = "2";
    public string EventType { get; set; } = "query_measurement";
    public string SessionId { get; set; }
    public string TimestampUtc { get; set; }
    public string TimestampLocal { get; set; }

    public string Shape { get; set; }
    public string Scale { get; set; }
    public string Complexity { get; set; }
    public string Engine { get; set; }
    public string MeasurementMode { get; set; } = "PersistentFullQuery";
    public string Status { get; set; } = "Success";
    public string ErrorMessage { get; set; }
    public string MeasurementPlan { get; set; } = "AdaptiveFullQuery";

    public string QueryHash { get; set; }
    public string QuerySql { get; set; }
    public string Table { get; set; }
    public string Operation { get; set; }
    public int ComplexityLevel { get; set; }
    public int PredicateCount { get; set; }
    public int JoinCount { get; set; }
    public int ProjectionCount { get; set; }
    public bool SelectAll { get; set; }
    public string OrderBy { get; set; }
    public bool OrderByDescending { get; set; }

    public bool VerificationPassed { get; set; }
    public string VerificationError { get; set; }
    public string BaselineEngine { get; set; }

    public int WarmupIterations { get; set; }
    public int MeasureIterations { get; set; }
    public int ConfiguredMeasureIterations { get; set; }
    public int LargeResultRowThreshold { get; set; }
    public int LargeResultMeasureIterations { get; set; }
    public int MeasurementTimeoutSeconds { get; set; }
    public int ResultRowCount { get; set; }
    public double AverageMs { get; set; }
    public double MedianMs { get; set; }
    public double MinMs { get; set; }
    public double P95Ms { get; set; }
    public double P99Ms { get; set; }
    public double MaxMs { get; set; }
    public long AllocatedBytesPerOp { get; set; }
    public long TotalAllocatedBytes { get; set; }
    public bool AllocationMeasurementSupported { get; set; }
    public string AllocationMeasurementNote { get; set; }
    public int Gen0GcCount { get; set; }
    public int Gen1GcCount { get; set; }
    public int Gen2GcCount { get; set; }
    public int TotalGcCount { get; set; }

    public string DataSource { get; set; }
    public long DataSourceBytes { get; set; }
    public string UnityVersion { get; set; }
    public string Platform { get; set; }
    public bool IsEditor { get; set; }
    public string DeviceName { get; set; }
    public string ProcessorType { get; set; }
    public int ProcessorCount { get; set; }
    public int SystemMemorySizeMb { get; set; }
}

[Serializable]
public sealed class BenchmarkBulkLoadLogEntry
{
    public string SchemaVersion { get; set; } = "2";
    public string EventType { get; set; } = "bulk_load_measurement";
    public string SessionId { get; set; }
    public string TimestampUtc { get; set; }
    public string TimestampLocal { get; set; }

    public string Shape { get; set; }
    public string Scale { get; set; }
    public string Complexity { get; set; }
    public string Engine { get; set; }
    public string MeasurementMode { get; set; } = "BulkLoad";
    public bool IsSuccess { get; set; }

    public double ExecutionTimeMs { get; set; }
    public long ManagedMemoryDeltaBytes { get; set; }
    public long TotalAllocatedBytes { get; set; }
    public long RetainedMemoryBytes { get; set; }
    public bool AllocationMeasurementSupported { get; set; }
    public string AllocationMeasurementNote { get; set; }
    public int CollectionCount { get; set; }
    public int CollectionCountGen0 { get; set; }
    public int CollectionCountGen1 { get; set; }
    public int CollectionCountGen2 { get; set; }
    public int RootOrContainerCount { get; set; }

    public string DataSource { get; set; }
    public long DataSourceBytes { get; set; }
    public string UnityVersion { get; set; }
    public string Platform { get; set; }
    public bool IsEditor { get; set; }
    public string DeviceName { get; set; }
    public string ProcessorType { get; set; }
    public int ProcessorCount { get; set; }
    public int SystemMemorySizeMb { get; set; }
}

public static class BenchmarkLogger
{
    /// <summary>쿼리 측정 로그의 상태. 검증 불일치 표본은 "Success"가 아니므로 유효 성능 집계에서 제외된다.</summary>
    public static string QueryStatusFor(bool verificationPassed) => verificationPassed ? "Success" : "VerificationFailed";

    private static string LogFolderPath => Application.isEditor
        ? Path.Combine(Application.dataPath, "Logs")
        : Path.Combine(Application.persistentDataPath, "Logs");
    private static string LogFilePath => Path.Combine(LogFolderPath, "Benchmark_Results.txt");

    /// <summary>
    /// 벤치마크 결과를 날짜/시간 스탬프와 함께 텍스트 파일에 추가합니다.
    /// </summary>
    /// <param name="formatType">SQL, JSON, SO, Binary 등 포맷 이름</param>
    /// <param name="scale">S100, S1K, S10K, S100K 등 데이터 규모</param>
    /// <param name="complexity">C1_Low, C2_Mid, C3_High 등 복잡도</param>
    /// <param name="elapsedMs">측정된 소요 시간 (ms)</param>
    /// <param name="allocatedBytes">측정된 메모리 할당량 (Bytes)</param>
    public static void AppendLog(string formatType, string scale, string complexity, double elapsedMs, long allocatedBytes = 0)
    {
        try
        {
            // 1. Logs 폴더가 없으면 자동 생성
            if (!Directory.Exists(LogFolderPath))
            {
                Directory.CreateDirectory(LogFolderPath);
            }

            // 2. 타임스탬프 생성 (예: [2026-10-01 16:30:00])
            string timeStamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            // 3. 로그 텍스트 포맷팅
            string logEntry = $"[{timeStamp}] [{formatType}] [{scale}] [{complexity}] | Execution Time: {elapsedMs:F3} ms | Memory: {allocatedBytes / 1024.0 / 1024.0:F2} MB\n";

            // 4. 기존 파일 내용 유지하며 하단에 추가 (StreamWriter append = true)
            File.AppendAllText(LogFilePath, logEntry, System.Text.Encoding.UTF8);

            Debug.Log($"<color=green>[BenchmarkLogger]</color> 로그 추가 완료: {logEntry.Trim()}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[BenchmarkLogger] 로그 저장 실패: {ex.Message}");
        }
    }

    public static void AppendQueryLog(BenchmarkQueryLogEntry entry)
    {
        if (entry == null) return;

        try
        {
            if (!Directory.Exists(LogFolderPath))
            {
                Directory.CreateDirectory(LogFolderPath);
            }

            string json = JsonConvert.SerializeObject(entry, Formatting.None);
            File.AppendAllText(LogFilePath, $"[QUERY_JSON] {json}{Environment.NewLine}", System.Text.Encoding.UTF8);
            Debug.Log($"<color=green>[BenchmarkLogger]</color> 상세 쿼리 로그 추가 완료: {entry.Engine}/{entry.Shape}/{entry.Scale}/{entry.Complexity} ({entry.QueryHash})");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[BenchmarkLogger] 상세 쿼리 로그 저장 실패: {ex.Message}");
        }
    }

    public static void AppendBulkLoadLog(BenchmarkBulkLoadLogEntry entry)
    {
        if (entry == null) return;

        try
        {
            if (!Directory.Exists(LogFolderPath))
            {
                Directory.CreateDirectory(LogFolderPath);
            }

            string json = JsonConvert.SerializeObject(entry, Formatting.None);
            File.AppendAllText(LogFilePath, $"[BULK_JSON] {json}{Environment.NewLine}", System.Text.Encoding.UTF8);
            Debug.Log($"<color=green>[BenchmarkLogger]</color> 상세 벌크 로드 로그 추가 완료: {entry.Engine}/{entry.Shape}/{entry.Scale}/{entry.Complexity}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[BenchmarkLogger] 상세 벌크 로드 로그 저장 실패: {ex.Message}");
        }
    }

    public static string CreateQueryHash(string query)
    {
        if (string.IsNullOrEmpty(query)) return string.Empty;

        using (var sha = SHA256.Create())
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(query);
            byte[] hash = sha.ComputeHash(bytes);
            return BitConverter.ToString(hash).Replace("-", string.Empty).Substring(0, 16);
        }
    }

    public static long GetDataSourceSizeBytes(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;

        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (!Directory.Exists(path)) return 0;

            long total = 0;
            foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return total;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 새로운 벤치마크 세션 시작 시 구분을 위한 헤더 라인 추가
    /// </summary>
    public static void LogSessionStart(string sessionName = "Benchmark Session")
    {
        if (!Directory.Exists(LogFolderPath))
        {
            Directory.CreateDirectory(LogFolderPath);
        }

        string header = $"\n======================================================\n" +
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] START: {sessionName}\n" +
                        $"======================================================\n";

        File.AppendAllText(LogFilePath, header, System.Text.Encoding.UTF8);
    }

    public static void LogQuerySessionStart(
        string sessionId,
        string shape,
        string scale,
        string complexity,
        string query,
        int warmupIterations,
        int measureIterations,
        int largeResultRowThreshold = 0,
        int largeResultMeasureIterations = 0,
        int measurementTimeoutSeconds = 0)
    {
        if (!Directory.Exists(LogFolderPath))
        {
            Directory.CreateDirectory(LogFolderPath);
        }

        var entry = new
        {
            SchemaVersion = "2",
            EventType = "query_session_start",
            SessionId = sessionId,
            TimestampUtc = DateTime.UtcNow.ToString("o"),
            TimestampLocal = DateTime.Now.ToString("o"),
            Shape = shape,
            Scale = scale,
            Complexity = complexity,
            QueryHash = CreateQueryHash(query),
            QuerySql = query,
            WarmupIterations = warmupIterations,
            MeasureIterations = measureIterations,
            MeasurementPlan = "AdaptiveFullQuery",
            ConfiguredMeasureIterations = measureIterations,
            LargeResultRowThreshold = largeResultRowThreshold,
            LargeResultMeasureIterations = largeResultMeasureIterations,
            MeasurementTimeoutSeconds = measurementTimeoutSeconds,
            UnityVersion = Application.unityVersion,
            Platform = Application.platform.ToString(),
            IsEditor = Application.isEditor,
            DeviceName = SystemInfo.deviceName,
            ProcessorType = SystemInfo.processorType,
            ProcessorCount = SystemInfo.processorCount,
            SystemMemorySizeMb = SystemInfo.systemMemorySize
        };

        File.AppendAllText(
            LogFilePath,
            $"[SESSION_JSON] {JsonConvert.SerializeObject(entry, Formatting.None)}{Environment.NewLine}",
            System.Text.Encoding.UTF8);
    }

    public static void LogQuerySessionEnd(
        string sessionId,
        string status,
        int enginesAttempted,
        string message = null)
    {
        try
        {
            if (!Directory.Exists(LogFolderPath))
            {
                Directory.CreateDirectory(LogFolderPath);
            }

            var entry = new
            {
                SchemaVersion = "2",
                EventType = "query_session_end",
                SessionId = sessionId,
                TimestampUtc = DateTime.UtcNow.ToString("o"),
                TimestampLocal = DateTime.Now.ToString("o"),
                Status = status,
                EnginesAttempted = enginesAttempted,
                Message = message
            };

            File.AppendAllText(
                LogFilePath,
                $"[SESSION_JSON] {JsonConvert.SerializeObject(entry, Formatting.None)}{Environment.NewLine}",
                System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[BenchmarkLogger] 쿼리 세션 종료 로그 저장 실패: {ex.Message}");
        }
    }
}
