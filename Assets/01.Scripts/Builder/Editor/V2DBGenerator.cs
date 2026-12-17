using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

public sealed class V2DBGenerator : EditorWindow
{
    private const string WindowTitle = "Benchmark DB Generator V2";

    [Flags]
    internal enum Formats { None = 0, SQLite = 1, LiteDB = 2, All = SQLite | LiteDB }

    [Flags]
    internal enum Shapes { None = 0, Relational = 1, Document = 2, Sparse = 4, All = Relational | Document | Sparse }

    [Flags]
    internal enum Distributions { None = 0, FixedV1 = 1, WeightedV1 = 2, All = FixedV1 | WeightedV1 }

    private static readonly (Formats Flag, V2StorageFormat Format, Shapes ShapeFlag, DataShape Shape)[] StorageChoices =
    {
        (Formats.SQLite, V2StorageFormat.SQLite, Shapes.Relational, DataShape.Relational),
        (Formats.SQLite, V2StorageFormat.SQLite, Shapes.Document, DataShape.Document),
        (Formats.LiteDB, V2StorageFormat.LiteDB, Shapes.Relational, DataShape.Relational),
        (Formats.LiteDB, V2StorageFormat.LiteDB, Shapes.Document, DataShape.Document),
        (Formats.SQLite, V2StorageFormat.SQLite, Shapes.Sparse, DataShape.Sparse),
        (Formats.LiteDB, V2StorageFormat.LiteDB, Shapes.Sparse, DataShape.Sparse),
    };

    private static readonly (TargetScale Flag, DataScale Scale)[] ScaleChoices =
    {
        (TargetScale.S100, DataScale.S100), (TargetScale.S1K, DataScale.S1K),
        (TargetScale.S10K, DataScale.S10K), (TargetScale.S100K, DataScale.S100K),
    };

    private static readonly (TargetComplexity Flag, DataComplexity Complexity)[] ComplexityChoices =
    {
        (TargetComplexity.C1_Low, DataComplexity.C1_Low), (TargetComplexity.C2_Mid, DataComplexity.C2_Mid),
        (TargetComplexity.C3_High, DataComplexity.C3_High),
    };

    private static readonly (Distributions Flag, DistributionProfile Profile)[] DistributionChoices =
    {
        (Distributions.FixedV1, DistributionProfile.FixedV1), (Distributions.WeightedV1, DistributionProfile.WeightedV1),
    };

    [SerializeField] private Formats _formats = Formats.All;
    [SerializeField] private Shapes _shapes = Shapes.All;
    [SerializeField] private TargetScale _scales = TargetScale.S100 | TargetScale.S1K;
    [SerializeField] private TargetComplexity _complexities = TargetComplexity.All;
    [SerializeField] private int _seed = 42;
    // 이전 버전의 단일 분포 설정. 다중 선택으로 한 번 옮긴 뒤에는 쓰지 않는다.
    [SerializeField] private DistributionProfile _distribution = DistributionProfile.FixedV1;
    [SerializeField] private Distributions _distributions = Distributions.FixedV1;
    [SerializeField] private bool _distributionsMigrated;

    // ---------------- 실행 상태 (도메인 안에서 창과 무관하게 유지) ----------------

    private enum RunKind { Selected, All, Verify }

    private sealed class ActiveRun
    {
        public RunKind Kind;
        public V2Plan Plan;
        public CancellationTokenSource Cancellation;
        public Task<V2RunResult> Task;
        public volatile V2RunProgress Progress;
        public bool ProgressBarShown;
    }

    private static ActiveRun s_active;
    private static string s_lastSummary;

    /// <summary>실행 중 중복 시작 방지. 메인 스레드에서만 호출한다.</summary>
    internal static bool IsRunning => s_active != null;

    [MenuItem("Tools/Benchmark Data Generator V2...")]
    public static void ShowWindow()
    {
        var window = GetWindow<V2DBGenerator>(WindowTitle);
        window.minSize = new Vector2(460f, 520f);
        window.Show();
    }

    private void OnEnable()
    {
        if (!_distributionsMigrated)
        {
            _distributions = ToFlag(_distribution);
            _distributionsMigrated = true;
        }
    }

    private void OnDestroy()
    {
        // 창을 닫아도 작업자가 끝날 때까지 실행 상태와 update 콜백은 유지한다.
        if (s_active != null) s_active.Cancellation.Cancel();
    }

    private static Distributions ToFlag(DistributionProfile profile) =>
        DistributionChoices.Where(c => c.Profile == profile).Select(c => c.Flag).DefaultIfEmpty(Distributions.FixedV1).First();

    private void OnGUI()
    {
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("V2 벤치마크 데이터 생성 설정", EditorStyles.boldLabel);
        EditorGUILayout.Space(4);
        using (new EditorGUI.DisabledScope(IsRunning))
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                _formats = (Formats)EditorGUILayout.EnumFlagsField("대상 포맷 (Format)", _formats);
                _shapes = (Shapes)EditorGUILayout.EnumFlagsField("데이터 형태 (Shape)", _shapes);
                _scales = (TargetScale)EditorGUILayout.EnumFlagsField("데이터 스케일 (Scale)", _scales);
                _complexities = (TargetComplexity)EditorGUILayout.EnumFlagsField("데이터 복잡도 (Complexity)", _complexities);
                _distributions = (Distributions)EditorGUILayout.EnumFlagsField("인벤토리 분포 (Distribution)", _distributions);
            }

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("전체 선택"))
                {
                    _formats = Formats.All;
                    _shapes = Shapes.All;
                    _scales = TargetScale.All;
                    _complexities = TargetComplexity.All;
                    _distributions = Distributions.All;
                }
                if (GUILayout.Button("선택 초기화"))
                {
                    _formats = Formats.None;
                    _shapes = Shapes.None;
                    _scales = TargetScale.None;
                    _complexities = TargetComplexity.None;
                    _distributions = Distributions.None;
                }
            }

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("생성 파라미터", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                _seed = EditorGUILayout.IntField("Random Seed", _seed);
        }

        var selection = SelectAxes(_formats, _shapes, _scales, _complexities, _distributions);
        int selected = CountSelected(selection);
        int all = CountSelected(AllSelection());
        EditorGUILayout.Space(8);
        string storeNames = string.Join(", ", selection.Stores.Select(store => $"{store.Format} × {store.Shape}"));
        string selectionText = selection.Stores.Length > 0 ? $"선택한 저장 조합: {storeNames}" : "선택한 포맷과 Shape에 지원되는 저장 조합이 없습니다.";
        EditorGUILayout.HelpBox($"{selectionText}\n지원 조합: SQLite/LiteDB × Relational/Document/Sparse\n"
            + $"Generate Selected·Verify Existing 대상: {selected}개 (저장 조합 {selection.Stores.Length} × Scale {selection.Scales.Length} × Complexity {selection.Complexities.Length} × Distribution {selection.Distributions.Length}), Seed {_seed}\n"
            + $"Generate All 대상: {all}개 (현재 Seed {_seed}의 모든 축, 선택 상태는 유지)\n"
            + $"출력 경로: Assets/StreamingAssets/{V2DatasetPath.RootFolderName}", selected > 0 ? MessageType.Info : MessageType.Warning);

        EditorGUILayout.Space(10);
        using (new EditorGUI.DisabledScope(IsRunning))
        {
            using (new EditorGUI.DisabledScope(selected == 0))
                if (GUILayout.Button($"Generate Selected ({selected})", GUILayout.Height(30)))
                    StartRun(RunKind.Selected, selection);
            if (GUILayout.Button($"Generate All ({all})", GUILayout.Height(30)))
                StartRun(RunKind.All, AllSelection());
            using (new EditorGUI.DisabledScope(selected == 0))
                if (GUILayout.Button($"Verify Existing ({selected})", GUILayout.Height(30)))
                    StartRun(RunKind.Verify, selection);
        }

        if (s_active != null)
        {
            var p = s_active.Progress;
            EditorGUILayout.Space(8);
            bool cancelling = s_active.Cancellation.IsCancellationRequested;
            EditorGUILayout.HelpBox($"{s_active.Kind} 실행 중 {p?.Completed ?? 0}/{p?.Total ?? s_active.Plan.Count}{(cancelling ? " — 취소 요청됨, 다음 안전 지점에서 멈춤" : "")}\n"
                + $"{p?.Current}\n단계: {p?.Step}", MessageType.None);
            using (new EditorGUI.DisabledScope(cancelling))
                if (GUILayout.Button("Cancel")) s_active.Cancellation.Cancel();
        }
        else if (!string.IsNullOrEmpty(s_lastSummary))
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.HelpBox("마지막 실행: " + s_lastSummary, MessageType.None);
        }
    }

    // ---------------- 선택 (GUI와 배치가 같은 로직을 쓴다) ----------------

    internal sealed class SelectionAxes
    {
        public (V2StorageFormat Format, DataShape Shape)[] Stores;
        public DataScale[] Scales;
        public DataComplexity[] Complexities;
        public DistributionProfile[] Distributions;
    }

    internal static (V2StorageFormat Format, DataShape Shape)[] SelectedStores(Formats formats, Shapes shapes) =>
        StorageChoices.Where(choice => (formats & choice.Flag) != 0 && (shapes & choice.ShapeFlag) != 0
            && V2DatasetBuilder.IsSupported(choice.Format, choice.Shape))
            .Select(choice => (choice.Format, choice.Shape)).ToArray();

    internal static SelectionAxes SelectAxes(Formats formats, Shapes shapes, TargetScale scales, TargetComplexity complexities, Distributions distributions) => new SelectionAxes
    {
        Stores = SelectedStores(formats, shapes),
        Scales = ScaleChoices.Where(c => (scales & c.Flag) != 0).Select(c => c.Scale).ToArray(),
        Complexities = ComplexityChoices.Where(c => (complexities & c.Flag) != 0).Select(c => c.Complexity).ToArray(),
        Distributions = DistributionChoices.Where(c => (distributions & c.Flag) != 0).Select(c => c.Profile).ToArray(),
    };

    internal static SelectionAxes AllSelection() =>
        SelectAxes(Formats.All, Shapes.All, TargetScale.All, TargetComplexity.All, Distributions.All);

    /// <summary>선택 건수 = 지원 저장 조합 × Scale × Complexity × Distribution. 축 하나라도 비면 0.</summary>
    internal static int CountSelected(SelectionAxes s) => s.Stores.Length * s.Scales.Length * s.Complexities.Length * s.Distributions.Length;

    internal static V2Plan Plan(string outputRoot, SelectionAxes s, int seed) =>
        V2DatasetPlanner.Create(outputRoot, s.Stores, s.Scales, s.Complexities, s.Distributions, seed);

    // ---------------- 실행 (작업자 1개 + 메인 스레드 폴링) ----------------

    private void StartRun(RunKind kind, SelectionAxes selection)
    {
        if (IsRunning) { Debug.LogWarning($"[{WindowTitle}] 이미 실행 중입니다."); return; }
        // 현재 선택과 시드를 복사해 계획한다. 창의 선택 상태는 바꾸지 않는다.
        var plan = Plan(Application.streamingAssetsPath, selection, _seed);
        if (plan.Count == 0) return;
        bool verifyOnly = kind == RunKind.Verify;
        var run = new ActiveRun { Kind = kind, Plan = plan, Cancellation = new CancellationTokenSource() };
        run.Progress = new V2RunProgress { Total = plan.Count, Step = "대기" };
        var token = run.Cancellation.Token;
        if (!verifyOnly) AssetDatabase.DisallowAutoRefresh();
        s_active = run;
        // 토큰은 Task.Run에 넘기지 않는다: 시작 전 취소도 실행기가 받아 NotRun으로 집계한다.
        run.Task = Task.Run(() => V2DatasetRunner.Run(plan, verifyOnly, token, p => run.Progress = p));
        EditorApplication.update += Poll;
    }

    /// <summary>메인 스레드: 진행 표시·취소 입력·완료 처리. Editor API는 여기서만 호출한다.</summary>
    private static void Poll()
    {
        var run = s_active;
        if (run == null) { EditorApplication.update -= Poll; return; }
        var p = run.Progress;
        if (!run.Task.IsCompleted)
        {
            float ratio = p == null || p.Total == 0 ? 0f : (float)p.Completed / p.Total;
            string info = $"{p?.Completed}/{p?.Total} {p?.Current} — {p?.Step}";
            run.ProgressBarShown = true;
            if (EditorUtility.DisplayCancelableProgressBar(WindowTitle, info, ratio)) run.Cancellation.Cancel();
            RepaintWindows();
            return;
        }

        EditorApplication.update -= Poll;
        s_active = null;
        V2RunResult result = null;
        try
        {
            if (run.ProgressBarShown) EditorUtility.ClearProgressBar();
            if (run.Task.IsFaulted) Debug.LogError($"[{WindowTitle}] 실행 오류\n{run.Task.Exception}");
            else result = run.Task.Result;
        }
        finally
        {
            if (run.Kind != RunKind.Verify) AssetDatabase.AllowAutoRefresh();
            run.Cancellation.Dispose();
        }

        if (result == null) { s_lastSummary = "실행 오류 (Console 참조)"; RepaintWindows(); return; }
        if (result.Count(V2ItemStatus.Created) > 0) AssetDatabase.Refresh();
        s_lastSummary = result.Summary;
        foreach (var r in result.Items.Where(i => i.Status == V2ItemStatus.Conflict || i.Status == V2ItemStatus.Failed))
            Debug.LogError($"[{WindowTitle}] {r.Status} {r.Item.Label} ({r.Stage}) {r.Item.Directory}\n{r.Message}");
        Debug.Log($"[{WindowTitle}] {run.Kind} {result.Summary}");
        RepaintWindows();
        if (run.Kind != RunKind.Verify)
            EditorUtility.DisplayDialog(WindowTitle, result.Summary + (result.Count(V2ItemStatus.Conflict) + result.Count(V2ItemStatus.Failed) > 0 ? "\n충돌·실패 사유는 Unity Console에서 확인할 수 있습니다." : ""), "OK");
    }

    private static void RepaintWindows()
    {
        foreach (var w in Resources.FindObjectsOfTypeAll<V2DBGenerator>()) w.Repaint();
    }
}
