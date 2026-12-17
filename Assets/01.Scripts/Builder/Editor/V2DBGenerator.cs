using System;
using System.IO;
using System.Linq;
using System.Threading;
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

    [SerializeField] private Formats _formats = Formats.All;
    [SerializeField] private Shapes _shapes = Shapes.All;
    [SerializeField] private TargetScale _scales = TargetScale.S100 | TargetScale.S1K;
    [SerializeField] private TargetComplexity _complexities = TargetComplexity.All;
    [SerializeField] private int _seed = 42;
    [SerializeField] private DistributionProfile _distribution = DistributionProfile.FixedV1;

    [MenuItem("Tools/Benchmark Data Generator V2...")]
    public static void ShowWindow()
    {
        var window = GetWindow<V2DBGenerator>(WindowTitle);
        window.minSize = new Vector2(420f, 380f);
        window.Show();
    }

    private void OnGUI()
    {
        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("V2 벤치마크 데이터 생성 설정", EditorStyles.boldLabel);
        EditorGUILayout.Space(4);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            _formats = (Formats)EditorGUILayout.EnumFlagsField("대상 포맷 (Format)", _formats);
            _shapes = (Shapes)EditorGUILayout.EnumFlagsField("데이터 형태 (Shape)", _shapes);
            _scales = (TargetScale)EditorGUILayout.EnumFlagsField("데이터 스케일 (Scale)", _scales);
            _complexities = (TargetComplexity)EditorGUILayout.EnumFlagsField("데이터 복잡도 (Complexity)", _complexities);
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
            }
            if (GUILayout.Button("선택 초기화"))
            {
                _formats = Formats.None;
                _shapes = Shapes.None;
                _scales = TargetScale.None;
                _complexities = TargetComplexity.None;
            }
        }

        EditorGUILayout.Space(8);
        EditorGUILayout.LabelField("생성 파라미터", EditorStyles.boldLabel);
        using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
        {
            _seed = EditorGUILayout.IntField("Random Seed", _seed);
            _distribution = (DistributionProfile)EditorGUILayout.EnumPopup("인벤토리 분포", _distribution);
        }

        var stores = SelectedStores(_formats, _shapes);
        var scales = ScaleChoices.Where(choice => (_scales & choice.Flag) != 0).Select(choice => choice.Scale).ToArray();
        var complexities = ComplexityChoices.Where(choice => (_complexities & choice.Flag) != 0).Select(choice => choice.Complexity).ToArray();
        int total = stores.Length * scales.Length * complexities.Length;

        EditorGUILayout.Space(8);
        string storeNames = string.Join(", ", stores.Select(store => $"{store.Format} × {store.Shape}"));
        string selection = stores.Length > 0 ? $"선택한 저장 조합: {storeNames}" : "선택한 포맷과 Shape에 지원되는 저장 조합이 없습니다.";
        EditorGUILayout.HelpBox($"{selection}\n지원 조합: SQLite × Relational, SQLite × Document, SQLite × Sparse, LiteDB × Relational, LiteDB × Document, LiteDB × Sparse\n"
            + $"생성 대상: {total}개 (Scale {scales.Length} × Complexity {complexities.Length} × 저장 조합 {stores.Length})\n"
            + $"출력 경로: Assets/StreamingAssets/{V2DatasetPath.RootFolderName}", total > 0 ? MessageType.Info : MessageType.Warning);

        EditorGUILayout.Space(10);
        using (new EditorGUI.DisabledScope(total == 0))
        {
            if (GUILayout.Button("선택한 조건으로 데이터 생성", GUILayout.Height(36)))
                RunGeneration(stores, scales, complexities, total);
        }
    }

    internal static (V2StorageFormat Format, DataShape Shape)[] SelectedStores(Formats formats, Shapes shapes) =>
        StorageChoices.Where(choice => (formats & choice.Flag) != 0 && (shapes & choice.ShapeFlag) != 0
            && V2DatasetBuilder.IsSupported(choice.Format, choice.Shape))
            .Select(choice => (choice.Format, choice.Shape)).ToArray();

    private void RunGeneration((V2StorageFormat Format, DataShape Shape)[] stores, DataScale[] scales,
        DataComplexity[] complexities, int total)
    {
        (int Created, int Reused, int Failed) counts;
        using (var cancellation = new CancellationTokenSource())
        {
            AssetDatabase.DisallowAutoRefresh();
            try
            {
                counts = GenerateSelected(Application.streamingAssetsPath, stores, scales, complexities, _seed, _distribution,
                    (info, completed) =>
                    {
                        if (EditorUtility.DisplayCancelableProgressBar(WindowTitle, info, (float)completed / total))
                            cancellation.Cancel();
                    }, cancellation.Token);
            }
            finally
            {
                AssetDatabase.AllowAutoRefresh();
                EditorUtility.ClearProgressBar();
            }
        }

        if (counts.Created > 0)
            AssetDatabase.Refresh();

        int cancelled = total - counts.Created - counts.Reused - counts.Failed;
        string summary = $"새로 생성 {counts.Created}개, 기존 검증 후 재사용 {counts.Reused}개, 실패 {counts.Failed}개, 취소 {cancelled}개";
        if (counts.Failed > 0)
            summary += "\n실패 사유는 Unity Console에서 확인할 수 있습니다.";
        EditorUtility.DisplayDialog(WindowTitle, summary, "OK");
    }

    internal static (int Created, int Reused, int Failed) GenerateSelected(string outputRoot,
        (V2StorageFormat Format, DataShape Shape)[] stores, DataScale[] scales, DataComplexity[] complexities,
        int seed, DistributionProfile distribution, Action<string, int> report, CancellationToken cancellation)
    {
        int created = 0, reused = 0, failed = 0;
        foreach (var scale in scales)
        foreach (var complexity in complexities)
        {
            var spec = new CanonicalDataSpec { RuntimeScale = scale, Complexity = complexity, DataSeed = seed, Distribution = distribution };
            string dataset = $"{scale} / {complexity}";
            report($"{dataset} — Canonical 데이터 생성", created + reused + failed);
            if (cancellation.IsCancellationRequested)
                return (created, reused, failed);

            CanonicalGenerationResult canonical;
            try
            {
                canonical = CanonicalDataGenerator.Generate(spec);
            }
            catch (Exception ex)
            {
                failed += stores.Length;
                Debug.LogError($"[{WindowTitle}] {dataset} Canonical 생성 실패\n{ex}");
                continue;
            }

            foreach (var (format, shape) in stores)
            {
                string target = $"{dataset} / {format} × {shape}";
                report(target, created + reused + failed);
                if (cancellation.IsCancellationRequested)
                    return (created, reused, failed);

                try
                {
                    var manifest = canonical.Manifest;
                    string directory = V2DatasetPath.ArtifactDirectory(outputRoot, format, shape, manifest.RuntimeScale, manifest.DatasetId);
                    if (Directory.Exists(directory))
                    {
                        var existing = V2DatasetBuilder.VerifyPublished(directory, format, shape);
                        if (existing.RestoredHash != manifest.CanonicalStateHash)
                            throw new V2ArtifactException(V2BuildStage.Hash, format, shape, $"기존 데이터의 Canonical 해시가 생성 결과와 다름: {directory}");
                        reused++;
                    }
                    else
                    {
                        V2DatasetBuilder.Build(canonical, spec, format, shape, outputRoot, cancellation,
                            stage => report($"{target} — {stage}", created + reused + failed));
                        created++;
                    }
                }
                catch (V2ArtifactException ex) when (ex.Stage == V2BuildStage.Cancelled)
                {
                    return (created, reused, failed);
                }
                catch (Exception ex)
                {
                    failed++;
                    Debug.LogError($"[{WindowTitle}] {target} 처리 실패\n{ex}");
                }
            }
        }

        return (created, reused, failed);
    }
}
