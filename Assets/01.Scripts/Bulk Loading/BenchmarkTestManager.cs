using Cysharp.Threading.Tasks;
using System;
using System.IO;
using System.Threading;
using UnityEngine;

public class BenchmarkTestManager : MonoBehaviour
{
    private sealed class VerificationState
    {
        public QueryResult Baseline;
        public string BaselineEngine;
        public int? EffectiveMeasureIterations;
        public bool HasFailure;
        public string LastFailure;
    }

    private sealed class QueryExecutionBundle
    {
        public QueryResult Verification;
        public BenchmarkQueryStats Stats;
    }

    [Header("UI 연결 참조")]
    [SerializeField] private BenchmarkRuntimeUI runtimeUI;

    [Header("정밀 쿼리 측정 설정")]
    [SerializeField] private int warmupIterations = 5;
    [SerializeField] private int measureIterations = 100;
    [SerializeField] private int largeResultRowThreshold = 10000; // 결과 행 수가 이 값 이상이면
    [SerializeField] private int largeResultMeasureIterations = 5; // 반복 횟수를 이 값(5회)으로 축소
    [SerializeField] private int measurementTimeoutSeconds = 300;

    private static readonly TargetFormat[] DbBulkFormats =
    {
        TargetFormat.SQLite_ORM,
        TargetFormat.SQLite_NativeC,
        TargetFormat.LiteDB,
        TargetFormat.RocksDB
    };

    private bool isRunningBenchmark = false;
    private CancellationTokenSource benchmarkCancellation;
    private ThreadSafeBenchmarkProgress activeProgress;

    private void Start()
    {
        if (runtimeUI == null)
        {
            runtimeUI = FindFirstObjectByType<BenchmarkRuntimeUI>();
            if (runtimeUI == null)
            {
                var uiObj = new GameObject("BenchmarkRuntimeUI_Auto");
                runtimeUI = uiObj.AddComponent<BenchmarkRuntimeUI>();
            }
        }

        runtimeUI.OnRunAllRequested -= HandleRunAllRequested;
        runtimeUI.OnRunAllRequested += HandleRunAllRequested;

        runtimeUI.OnRunQueryRequested -= HandleRunQueryRequested;
        runtimeUI.OnRunQueryRequested += HandleRunQueryRequested;

        runtimeUI.OnCancelRequested -= CancelRunningBenchmark;
        runtimeUI.OnCancelRequested += CancelRunningBenchmark;
    }

    private void OnDestroy()
    {
        if (runtimeUI != null)
        {
            runtimeUI.OnRunAllRequested -= HandleRunAllRequested;
            runtimeUI.OnRunQueryRequested -= HandleRunQueryRequested;
            runtimeUI.OnCancelRequested -= CancelRunningBenchmark;
        }

        benchmarkCancellation?.Cancel();
        benchmarkCancellation?.Dispose();
        benchmarkCancellation = null;
        ClearActiveProgress();
    }

    private void PublishProgressNow(ThreadSafeBenchmarkProgress progressChannel)
    {
        if (runtimeUI == null || progressChannel == null) return;
        if (progressChannel.TryRead(out BenchmarkProgress progress, out _))
        {
            HandleProgressChanged(progressChannel, progress);
        }
    }

    private void HandleProgressChanged(ThreadSafeBenchmarkProgress progressChannel, BenchmarkProgress progress)
    {
        if (runtimeUI == null || !ReferenceEquals(activeProgress, progressChannel)) return;
        runtimeUI.UpdateProgressLine(FormatProgress(progressChannel, progress));
    }

    private static string FormatProgress(ThreadSafeBenchmarkProgress channel, BenchmarkProgress progress)
    {
        int stagePercent = GetStagePercent(progress);

        string stageLabel = GetStageLabel(progress.Stage);
        string iterationText = progress.Total > 0
            ? $"{Math.Max(0, progress.Current)}/{progress.Total}"
            : "대기";
        return $"<color=#66E0FF>[{channel.EngineName}] {stageLabel} {BuildProgressBar(stagePercent)} ({iterationText})</color>";
    }

    private static int GetStagePercent(BenchmarkProgress progress)
    {
        if (progress.Stage == BenchmarkProgressStage.Completed) return 100;
        if (progress.Stage == BenchmarkProgressStage.Canceled || progress.Stage == BenchmarkProgressStage.Failed) return 0;

        double fraction = progress.Total <= 0
            ? 0
            : Math.Max(0, Math.Min(1, progress.Current / (double)progress.Total));

        int start;
        int end;
        switch (progress.Stage)
        {
            case BenchmarkProgressStage.Verification:
                start = 0;
                end = 10;
                break;
            case BenchmarkProgressStage.Preparing:
                start = 10;
                end = 15;
                break;
            case BenchmarkProgressStage.Warmup:
                start = 15;
                end = 25;
                break;
            case BenchmarkProgressStage.Measurement:
                start = 25;
                end = 95;
                break;
            case BenchmarkProgressStage.Finalizing:
                start = 95;
                end = 100;
                break;
            default:
                return 0;
        }

        return start + (int)Math.Round((end - start) * fraction);
    }

    private static string GetStageLabel(BenchmarkProgressStage stage)
    {
        switch (stage)
        {
            case BenchmarkProgressStage.Verification: return "검증";
            case BenchmarkProgressStage.Preparing: return "준비";
            case BenchmarkProgressStage.Warmup: return "워밍업";
            case BenchmarkProgressStage.Measurement: return "측정";
            case BenchmarkProgressStage.Finalizing: return "정리";
            case BenchmarkProgressStage.Completed: return "완료";
            case BenchmarkProgressStage.Canceled: return "취소";
            case BenchmarkProgressStage.Failed: return "실패";
            default: return "진행";
        }
    }

    private static string BuildProgressBar(int percent)
    {
        const int width = 24;
        int filled = (int)Math.Round(width * (percent / 100.0));
        filled = Math.Max(0, Math.Min(width, filled));
        return $"[{new string('=', filled)} {percent,3}% {new string('-', width - filled)}]";
    }

    private void SetActiveProgress(ThreadSafeBenchmarkProgress progress)
    {
        if (activeProgress != null)
        {
            activeProgress.ProgressChanged -= HandleProgressChanged;
        }

        activeProgress = progress;
        if (activeProgress != null)
        {
            activeProgress.ProgressChanged += HandleProgressChanged;
        }
    }

    private void ClearActiveProgress()
    {
        if (activeProgress != null)
        {
            activeProgress.ProgressChanged -= HandleProgressChanged;
        }
        activeProgress = null;

        if (runtimeUI != null)
        {
            runtimeUI.UpdateProgressLine(null);
        }
    }

    private static int CountSelectedQueryEngines(TargetFormat formats)
    {
        int count = 0;
        if (formats.HasFlag(TargetFormat.SQLite_ORM)) count++;
        if (formats.HasFlag(TargetFormat.SQLite_NativeC)) count++;
        if (formats.HasFlag(TargetFormat.LiteDB)) count++;
        if (formats.HasFlag(TargetFormat.RocksDB)) count++;
        return Math.Max(1, count);
    }

    private static int CountSelectedBulkFormats(TargetFormat formats)
    {
        int count = 0;
        for (int i = 0; i < DbBulkFormats.Length; i++)
        {
            if (formats.HasFlag(DbBulkFormats[i])) count++;
        }
        return Math.Max(1, count);
    }

    private void HandleRunAllRequested(DataShape shape, DataScale scale, DataComplexity complexity, TargetFormat targetFormats)
    {
        if (isRunningBenchmark)
        {
            runtimeUI.AppendOutput("<color=orange>이미 벤치마크가 진행 중입니다. 잠시만 기다려주세요.</color>");
            return;
        }

        runtimeUI.AppendOutput($"<color=cyan>=== [{shape} / {scale} / {complexity}] 전체 로드 벤치마크 시작 ===</color>");
        RunAllBenchmarksAsync(Application.streamingAssetsPath, shape, scale, complexity, targetFormats).Forget();
    }

    private void HandleRunQueryRequested(TargetFormat targetFormats, DataShape shape, DataScale scale, DataComplexity complexity, string query)
    {
        if (isRunningBenchmark)
        {
            runtimeUI.AppendOutput("<color=orange>이미 벤치마크가 진행 중입니다. 잠시만 기다려주세요.</color>");
            return;
        }

        runtimeUI.AppendOutput($"<color=yellow>=== 쿼리 벤치마크 측정 [{shape} / {scale} / {complexity}] (Warmup {warmupIterations} / Iter {measureIterations}) ===</color>\nQuery: {query}");
        RunQueriesAsync(Application.streamingAssetsPath, shape.ToString(), scale.ToString(), complexity.ToString(),
            $"GameData_{scale}_{complexity}_{shape}", targetFormats, query).Forget();
    }

    private CancellationToken BeginBenchmarkCancellation()
    {
        benchmarkCancellation?.Dispose();
        benchmarkCancellation = new CancellationTokenSource();
        return benchmarkCancellation.Token;
    }

    private void EndBenchmarkCancellation()
    {
        benchmarkCancellation?.Dispose();
        benchmarkCancellation = null;
    }

    private void CancelRunningBenchmark()
    {
        if (!isRunningBenchmark)
        {
            runtimeUI.AppendOutput("<color=orange>현재 실행 중인 벤치마크가 없습니다.</color>");
            return;
        }

        benchmarkCancellation?.Cancel();
        runtimeUI.AppendOutput("<color=orange>[취소 요청] 현재 엔진 작업이 끝나는 즉시 벤치마크를 중단합니다.</color>");
    }

    private int GetEffectiveMeasureIterations(int rowCount)
    {
        int normalIterations = Math.Max(1, measureIterations);
        int largeResultThreshold = Math.Max(1, largeResultRowThreshold);
        int largeResultIterations = Math.Max(1, largeResultMeasureIterations);
        return rowCount >= largeResultThreshold
            ? Math.Min(normalIterations, largeResultIterations)
            : normalIterations;
    }

    private void AppendQueryFailureLog(
        string sessionId,
        string shapeStr,
        string scaleStr,
        string compStr,
        string dataSourcePath,
        IQueryBenchmarkSession session,
        QuerySpec querySpec,
        string status,
        string errorMessage,
        bool verificationPassed,
        string verificationError)
    {
        BenchmarkLogger.AppendQueryLog(new BenchmarkQueryLogEntry
        {
            SessionId = sessionId,
            TimestampUtc = DateTime.UtcNow.ToString("o"),
            TimestampLocal = DateTime.Now.ToString("o"),
            Shape = shapeStr,
            Scale = scaleStr,
            Complexity = compStr,
            Engine = session?.FormatName ?? "Unknown",
            Status = status,
            ErrorMessage = errorMessage,
            QueryHash = BenchmarkLogger.CreateQueryHash(querySpec?.OriginalSql),
            QuerySql = querySpec?.OriginalSql,
            Table = querySpec?.Table,
            Operation = querySpec?.Operation.ToString(),
            ComplexityLevel = querySpec?.ComplexityLevel ?? 0,
            PredicateCount = querySpec?.Predicates.Count ?? 0,
            JoinCount = querySpec?.Joins.Count ?? 0,
            ProjectionCount = querySpec?.Projection.Count ?? 0,
            SelectAll = querySpec?.SelectAll ?? false,
            OrderBy = querySpec?.OrderByExpression,
            OrderByDescending = querySpec?.OrderByDescending ?? false,
            VerificationPassed = verificationPassed,
            VerificationError = verificationError,
            BaselineEngine = null,
            WarmupIterations = warmupIterations,
            MeasureIterations = 0,
            ConfiguredMeasureIterations = measureIterations,
            LargeResultRowThreshold = largeResultRowThreshold,
            LargeResultMeasureIterations = largeResultMeasureIterations,
            MeasurementTimeoutSeconds = measurementTimeoutSeconds,
            ResultRowCount = 0,
            DataSource = dataSourcePath,
            DataSourceBytes = BenchmarkLogger.GetDataSourceSizeBytes(dataSourcePath),
            UnityVersion = Application.unityVersion,
            Platform = Application.platform.ToString(),
            IsEditor = Application.isEditor,
            DeviceName = SystemInfo.deviceName,
            ProcessorType = SystemInfo.processorType,
            ProcessorCount = SystemInfo.processorCount,
            SystemMemorySizeMb = SystemInfo.systemMemorySize
        });
    }

    private async UniTaskVoid RunAllBenchmarksAsync(string saRoot, DataShape shape, DataScale scale, DataComplexity complexity, TargetFormat formats)
    {
        isRunningBenchmark = true;
        CancellationToken cancellationToken = BeginBenchmarkCancellation();
        try
        {
            if (!BulkLoadRegistry.TryGetModule(shape, out var module))
            {
                runtimeUI.AppendOutput($"<color=red>[전체 로드] 등록된 모듈 없음: {shape}</color>");
                return;
            }

            var ctx = new BulkLoadContext
            {
                StreamingAssetsRoot = saRoot,
                Shape = shape,
                Scale = scale,
                Complexity = complexity
            };

            string sessionId = Guid.NewGuid().ToString("N");
            BenchmarkLogger.LogSessionStart($"BulkLoad/{sessionId}/{shape}/{scale}/{complexity}");
            int formatCount = CountSelectedBulkFormats(formats);
            int formatIndex = 0;

            foreach (var format in DbBulkFormats)
            {
                if (!formats.HasFlag(format)) continue;
                cancellationToken.ThrowIfCancellationRequested();

                BenchmarkResult result = default;
                var progress = new ThreadSafeBenchmarkProgress(format.ToString(), ++formatIndex, formatCount);
                SetActiveProgress(progress);
                progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Measurement, 0, 1));
                PublishProgressNow(progress);
                runtimeUI.AppendOutput($"<color=cyan>[전체 로드 시작] {format}</color>");
                bool executed = await UniTask.RunOnThreadPool(
                    () => module.TryMeasure(format, ctx, out result),
                    cancellationToken: cancellationToken);
                progress.Report(new BenchmarkProgress(
                    executed ? BenchmarkProgressStage.Completed : BenchmarkProgressStage.Failed,
                    1,
                    1));
                PublishProgressNow(progress);
                if (executed)
                {
                    PrintResult(result, "[전체 로드]", ctx, sessionId, GetDataSourcePath(format, ctx));
                    await UniTask.Yield();
                }
            }

            // TODO: 비-DB 포맷(JSON, RawBinary, MessagePack, FlatBuffers) 전체 로드 모듈은 별도 최적화 후 추가 예정

            PublishProgressNow(activeProgress);
            runtimeUI.AppendOutput("<color=cyan>=== 전체 로드 벤치마크 완료 ===</color>");
        }
        catch (OperationCanceledException)
        {
            if (activeProgress != null)
            {
                activeProgress.Report(new BenchmarkProgress(BenchmarkProgressStage.Canceled, 0, 1));
                PublishProgressNow(activeProgress);
            }
            runtimeUI.AppendOutput("<color=orange>=== 전체 로드 벤치마크 취소됨 ===</color>");
        }
        catch (Exception ex)
        {
            runtimeUI.AppendOutput($"<color=red>[전체 로드 예외] {ex.Message}</color>");
        }
        finally
        {
            isRunningBenchmark = false;
            ClearActiveProgress();
            EndBenchmarkCancellation();
        }
    }

    private async UniTaskVoid RunQueriesAsync(string saRoot, string shapeStr, string scaleStr, string compStr, string fileName, TargetFormat targetFormats, string query)
    {
        isRunningBenchmark = true;
        CancellationToken cancellationToken = BeginBenchmarkCancellation();
        string sessionId = null;
        string sessionStatus = "Failed";
        string sessionMessage = null;
        int enginesAttempted = 0;
        try
        {
            QueryParseResult parsed = QuerySpecParser.Parse(query);
            if (!parsed.IsSuccess)
            {
                runtimeUI.AppendOutput($"<color=red>[쿼리 검증 실패] {parsed.ErrorMessage}</color>");
                return;
            }

            QuerySpec querySpec = parsed.Spec;
            sessionId = Guid.NewGuid().ToString("N");
            BenchmarkLogger.LogQuerySessionStart(
                sessionId,
                shapeStr,
                scaleStr,
                compStr,
                querySpec.OriginalSql,
                warmupIterations,
                measureIterations,
                largeResultRowThreshold,
                largeResultMeasureIterations,
                measurementTimeoutSeconds);

            var verificationState = new VerificationState();
            int engineCount = CountSelectedQueryEngines(targetFormats);

            if (targetFormats.HasFlag(TargetFormat.SQLite_ORM))
            {
                int engineIndex = ++enginesAttempted;
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(saRoot, "SQLite", shapeStr, scaleStr, $"{fileName}.db");
                using (var session = new SqliteORMQueryEngine(path))
                {
                    verificationState = await ExecuteSessionAndPrintAsync(session, querySpec, shapeStr, scaleStr, compStr, path, sessionId, verificationState, cancellationToken, engineIndex, engineCount);
                }
            }

            if (targetFormats.HasFlag(TargetFormat.SQLite_NativeC))
            {
                int engineIndex = ++enginesAttempted;
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(saRoot, "SQLite", shapeStr, scaleStr, $"{fileName}.db");
                using (var session = new SqliteNativeQueryEngine(path))
                {
                    verificationState = await ExecuteSessionAndPrintAsync(session, querySpec, shapeStr, scaleStr, compStr, path, sessionId, verificationState, cancellationToken, engineIndex, engineCount);
                }
            }

            if (targetFormats.HasFlag(TargetFormat.LiteDB))
            {
                int engineIndex = ++enginesAttempted;
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(saRoot, "LiteDB", shapeStr, scaleStr, $"{fileName}.db");
                using (var session = new LiteDbQueryEngine(path))
                {
                    verificationState = await ExecuteSessionAndPrintAsync(session, querySpec, shapeStr, scaleStr, compStr, path, sessionId, verificationState, cancellationToken, engineIndex, engineCount);
                }
            }

            if (targetFormats.HasFlag(TargetFormat.RocksDB))
            {
                int engineIndex = ++enginesAttempted;
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.Combine(saRoot, "RocksDB", shapeStr, scaleStr, fileName);
                using (var session = new RocksDbQueryEngine(path))
                {
                    verificationState = await ExecuteSessionAndPrintAsync(session, querySpec, shapeStr, scaleStr, compStr, path, sessionId, verificationState, cancellationToken, engineIndex, engineCount);
                }
            }

            PublishProgressNow(activeProgress);
            sessionStatus = cancellationToken.IsCancellationRequested
                ? "Canceled"
                : (verificationState.HasFailure ? "CompletedWithErrors" : "Completed");
            sessionMessage = verificationState.LastFailure;
            runtimeUI.AppendOutput(cancellationToken.IsCancellationRequested
                ? "<color=orange>=== 쿼리 벤치마크 측정 취소됨 ===</color>"
                : "<color=yellow>=== 쿼리 벤치마크 측정 완료 ===</color>");
        }
        catch (OperationCanceledException)
        {
            sessionStatus = "Canceled";
            sessionMessage = "사용자 취소 또는 전체 세션 제한 시간 초과";
            PublishProgressNow(activeProgress);
            runtimeUI.AppendOutput("<color=orange>=== 쿼리 벤치마크 측정 취소됨 ===</color>");
        }
        catch (Exception ex)
        {
            sessionStatus = "Failed";
            sessionMessage = ex.Message;
            runtimeUI.AppendOutput($"<color=red>[쿼리 벤치마크 예외] {ex.Message}</color>");
        }
        finally
        {
            if (!string.IsNullOrEmpty(sessionId))
            {
                BenchmarkLogger.LogQuerySessionEnd(sessionId, sessionStatus, enginesAttempted, sessionMessage);
            }
            isRunningBenchmark = false;
            ClearActiveProgress();
            EndBenchmarkCancellation();
        }
    }

    private async UniTask<VerificationState> ExecuteSessionAndPrintAsync(
        IQueryBenchmarkSession session,
        QuerySpec querySpec,
        string shapeStr,
        string scaleStr,
        string compStr,
        string dataSourcePath,
        string sessionId,
        VerificationState verificationState,
        CancellationToken cancellationToken,
        int engineIndex,
        int engineCount)
    {
        var progress = new ThreadSafeBenchmarkProgress(session?.FormatName, engineIndex, engineCount);
        SetActiveProgress(progress);
        progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Verification, 0, 1));
        PublishProgressNow(progress);

        using (var engineCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            if (measurementTimeoutSeconds > 0)
            {
                engineCancellation.CancelAfter(TimeSpan.FromSeconds(measurementTimeoutSeconds));
            }

            runtimeUI.AppendOutput($"<color=cyan>[측정 시작] {session.FormatName} | 제한 시간: {(measurementTimeoutSeconds > 0 ? measurementTimeoutSeconds + "초" : "없음")}</color>");

            QueryExecutionBundle execution;
            try
            {
                execution = await UniTask.RunOnThreadPool(() =>
                {
                    engineCancellation.Token.ThrowIfCancellationRequested();
                    progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Verification, 0, 1));
                    var bundle = new QueryExecutionBundle
                    {
                        Verification = session.ExecuteForVerification(querySpec)
                    };
                    progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Verification, 1, 1));

                    if (bundle.Verification != null && bundle.Verification.IsSuccess)
                    {
                        // 검증과 측정을 같은 작업 스레드에서 연속 실행해 엔진별
                        // 연결/네이티브 핸들의 스레드 친화성 영향을 줄인다.
                        int effectiveIterations = verificationState.EffectiveMeasureIterations
                            ?? GetEffectiveMeasureIterations(bundle.Verification.Rows.Count);
                        verificationState.EffectiveMeasureIterations = effectiveIterations;
                        bundle.Stats = BenchmarkRunner.MeasureQuerySession(
                            session,
                            querySpec,
                            warmupIterations,
                            effectiveIterations,
                            engineCancellation.Token,
                            progress);
                    }

                    return bundle;
                }, cancellationToken: engineCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                string reason = cancellationToken.IsCancellationRequested ? "사용자 취소" : "엔진별 제한 시간 초과";
                progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Canceled, 0, 1));
                PublishProgressNow(progress);
                verificationState.HasFailure = true;
                verificationState.LastFailure = $"{session.FormatName}: {reason}";
                AppendQueryFailureLog(sessionId, shapeStr, scaleStr, compStr, dataSourcePath, session, querySpec,
                    cancellationToken.IsCancellationRequested ? "Canceled" : "Timeout",
                    reason, false, reason);
                runtimeUI.AppendOutput($"<color=orange>[측정 중단] {session.FormatName}: {reason}</color>");
                return verificationState;
            }

            PublishProgressNow(progress);
            runtimeUI.AppendOutput($"<color=cyan>[측정 완료] {session.FormatName}</color>");

            QueryResult verification = execution.Verification;
            if (verification == null || !verification.IsSuccess)
            {
                string error = verification?.ErrorMessage ?? "알 수 없는 오류";
                progress.Report(new BenchmarkProgress(BenchmarkProgressStage.Failed, 0, 1));
                PublishProgressNow(progress);
                verificationState.HasFailure = true;
                verificationState.LastFailure = $"{session.FormatName}: {error}";
                AppendQueryFailureLog(sessionId, shapeStr, scaleStr, compStr, dataSourcePath, session, querySpec,
                    "VerificationFailed", error, false, error);
                runtimeUI.AppendOutput($"<color=red>[검증 실패] {session.FormatName}: {error}</color>");
                return verificationState;
            }

            bool verificationPassed = true;
            string verificationError = null;
            if (verificationState.Baseline == null)
            {
                verificationState.Baseline = verification;
                verificationState.BaselineEngine = session.FormatName;
                runtimeUI.AppendOutput($"<color=green>[기준 결과 등록] {session.FormatName}</color> (Rows: {verification.Rows.Count})");
            }
            else if (verification.IsEquivalentTo(verificationState.Baseline, querySpec, out string diffReason))
            {
                runtimeUI.AppendOutput($"<color=green>[검증 성공] {session.FormatName}</color> (Rows: {verification.Rows.Count})");
            }
            else
            {
                verificationPassed = false;
                verificationError = diffReason;
                verificationState.HasFailure = true;
                verificationState.LastFailure = $"{session.FormatName}: {diffReason}";
                runtimeUI.AppendOutput($"<color=orange>[구조 차이/검증 불일치] {session.FormatName}: {diffReason}</color>");
            }

            BenchmarkQueryStats stats = execution.Stats;

            if (!stats.IsSuccess)
            {
                string statusColor = stats.IsCanceled ? "orange" : "red";
                progress.Report(new BenchmarkProgress(
                    stats.IsCanceled ? BenchmarkProgressStage.Canceled : BenchmarkProgressStage.Failed,
                    0,
                    1));
                PublishProgressNow(progress);
                verificationState.HasFailure = true;
                verificationState.LastFailure = $"{session.FormatName}: {stats.ErrorMessage}";
                AppendQueryFailureLog(sessionId, shapeStr, scaleStr, compStr, dataSourcePath, session, querySpec,
                    stats.IsCanceled ? "Canceled" : "MeasurementFailed",
                    stats.ErrorMessage, verificationPassed, verificationError);
                runtimeUI.AppendOutput($"<color={statusColor}>[측정 {(stats.IsCanceled ? "중단" : "실패")}] {session.FormatName}: {stats.ErrorMessage}</color>");
                return verificationState;
            }

            string allocationText = stats.AllocationMeasurementSupported
                ? $"{stats.AllocBytesPerOp:N0} Bytes/op"
                : $"측정 불가 ({stats.AllocationMeasurementNote})";
            string log = $"<b>[정밀 쿼리 측정] [{stats.FormatName}]</b> (Rows: {stats.RowCount})\n" +
                         $"Avg: <color=yellow>{stats.AvgMs:F4} ms</color> | Median: {stats.MedianMs:F4} ms | Min: {stats.MinMs:F4} ms | P95: {stats.P95Ms:F4} ms | P99: {stats.P99Ms:F4} ms | Max: {stats.MaxMs:F4} ms\n" +
                         $"할당: <color=green>{allocationText}</color> | GC: Gen0 {stats.Gen0GcCount} / Gen1 {stats.Gen1GcCount} / Gen2 {stats.Gen2GcCount} ({stats.Iterations}회 기준)";
            runtimeUI.AppendOutput(log);

            BenchmarkLogger.AppendQueryLog(new BenchmarkQueryLogEntry
            {
            SessionId = sessionId,
            TimestampUtc = DateTime.UtcNow.ToString("o"),
            TimestampLocal = DateTime.Now.ToString("o"),
            Shape = shapeStr,
            Scale = scaleStr,
            Complexity = compStr,
            Engine = stats.FormatName,
            Status = BenchmarkLogger.QueryStatusFor(verificationPassed),
            MeasurementPlan = "AdaptiveFullQuery",
            QueryHash = BenchmarkLogger.CreateQueryHash(querySpec.OriginalSql),
            QuerySql = querySpec.OriginalSql,
            Table = querySpec.Table,
            Operation = querySpec.Operation.ToString(),
            ComplexityLevel = querySpec.ComplexityLevel,
            PredicateCount = querySpec.Predicates.Count,
            JoinCount = querySpec.Joins.Count,
            ProjectionCount = querySpec.Projection.Count,
            SelectAll = querySpec.SelectAll,
            OrderBy = querySpec.OrderByExpression,
            OrderByDescending = querySpec.OrderByDescending,
            VerificationPassed = verificationPassed,
            VerificationError = verificationError,
            BaselineEngine = verificationState.BaselineEngine,
            WarmupIterations = warmupIterations,
            MeasureIterations = stats.Iterations,
            ConfiguredMeasureIterations = measureIterations,
            LargeResultRowThreshold = largeResultRowThreshold,
            LargeResultMeasureIterations = largeResultMeasureIterations,
            MeasurementTimeoutSeconds = measurementTimeoutSeconds,
            ResultRowCount = stats.RowCount,
            AverageMs = stats.AvgMs,
            MedianMs = stats.MedianMs,
            MinMs = stats.MinMs,
            P95Ms = stats.P95Ms,
            P99Ms = stats.P99Ms,
            MaxMs = stats.MaxMs,
            AllocatedBytesPerOp = stats.AllocBytesPerOp,
            TotalAllocatedBytes = stats.TotalAllocatedBytes,
            AllocationMeasurementSupported = stats.AllocationMeasurementSupported,
            AllocationMeasurementNote = stats.AllocationMeasurementNote,
            Gen0GcCount = stats.Gen0GcCount,
            Gen1GcCount = stats.Gen1GcCount,
            Gen2GcCount = stats.Gen2GcCount,
            TotalGcCount = stats.TotalGcCount,
            DataSource = dataSourcePath,
            DataSourceBytes = BenchmarkLogger.GetDataSourceSizeBytes(dataSourcePath),
            UnityVersion = Application.unityVersion,
            Platform = Application.platform.ToString(),
            IsEditor = Application.isEditor,
            DeviceName = SystemInfo.deviceName,
            ProcessorType = SystemInfo.processorType,
            ProcessorCount = SystemInfo.processorCount,
            SystemMemorySizeMb = SystemInfo.systemMemorySize
            });
            await UniTask.Yield();
            return verificationState;
        }
    }

    private void PrintResult(BenchmarkResult result, string category, BulkLoadContext context, string sessionId, string dataSourcePath)
    {
        if (result.FormatName.Contains("FAILED"))
        {
            runtimeUI.AppendOutput($"[{result.FormatName}] 측정 실패로 스킵합니다.");
        }

        string log = $"<b>{category} [{result.FormatName}]</b>\n" +
                     $"시간: <color=yellow>{result.ExecutionTimeMs:F2} ms</color> | " +
                     $"메모리 할당: <color=green>{result.AllocatedMemoryBytes / 1024.0 / 1024.0:F2} MB</color> | " +
                     $"GC 발생: {result.CollectionCount}회";

        runtimeUI.AppendOutput(log);

        BenchmarkLogger.AppendBulkLoadLog(new BenchmarkBulkLoadLogEntry
        {
            SessionId = sessionId,
            TimestampUtc = DateTime.UtcNow.ToString("o"),
            TimestampLocal = DateTime.Now.ToString("o"),
            Shape = context.ShapeStr,
            Scale = context.ScaleStr,
            Complexity = context.ComplexityStr,
            Engine = result.FormatName,
            IsSuccess = !result.FormatName.Contains("FAILED"),
            ExecutionTimeMs = result.ExecutionTimeMs,
            ManagedMemoryDeltaBytes = result.AllocatedMemoryBytes,
            TotalAllocatedBytes = result.TotalAllocatedBytes,
            RetainedMemoryBytes = result.RetainedMemoryBytes,
            AllocationMeasurementSupported = result.AllocationMeasurementSupported,
            AllocationMeasurementNote = result.AllocationMeasurementNote,
            CollectionCount = result.CollectionCount,
            CollectionCountGen0 = result.Gen0CollectionCount,
            CollectionCountGen1 = result.Gen1CollectionCount,
            CollectionCountGen2 = result.Gen2CollectionCount,
            DataSource = dataSourcePath,
            DataSourceBytes = BenchmarkLogger.GetDataSourceSizeBytes(dataSourcePath),
            UnityVersion = Application.unityVersion,
            Platform = Application.platform.ToString(),
            IsEditor = Application.isEditor,
            DeviceName = SystemInfo.deviceName,
            ProcessorType = SystemInfo.processorType,
            ProcessorCount = SystemInfo.processorCount,
            SystemMemorySizeMb = SystemInfo.systemMemorySize
        });
    }

    private static string GetDataSourcePath(TargetFormat format, BulkLoadContext context)
    {
        switch (format)
        {
            case TargetFormat.RocksDB:
                return context.GetDbFolderPath("RocksDB");
            case TargetFormat.LiteDB:
                return context.GetDbFilePath("LiteDB");
            case TargetFormat.SQLite_ORM:
            case TargetFormat.SQLite_NativeC:
                return context.GetDbFilePath("SQLite");
            default:
                return string.Empty;
        }
    }
}
