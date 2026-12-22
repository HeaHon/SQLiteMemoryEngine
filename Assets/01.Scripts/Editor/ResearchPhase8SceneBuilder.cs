using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// ResearchExperiment.unity와 EntityView.prefab을 Editor에서 한 번 생성해 저장한다. 저장된 씬은 Unity에서 직접 편집할 수 있으며
/// 런타임에는 UI를 만들지 않는다. 이미 있는 씬/프리팹은 덮어쓰지 않는다(수동 편집 보존).
///   Unity -batchmode -projectPath … -executeMethod ResearchPhase8SceneBuilder.CreateBatch
/// </summary>
public static class ResearchPhase8SceneBuilder
{
    public const string ScenePath = "Assets/00.Scenes/ResearchExperiment.unity", PrefabPath = "Assets/Prefabs/ResearchExperiment/EntityView.prefab";
    static DefaultControls.Resources res;

    [MenuItem("Research/Phase 8/Create ResearchExperiment Scene")]
    public static void CreateMenu() { try { Create(); } catch (Exception ex) { Debug.LogError("[Phase8Scene] " + ex); } }

    public static void CreateBatch()
    {
        int code = 0;
        try { Create(); } catch (Exception ex) { Debug.LogError("[Phase8Scene] " + ex); code = 2; }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }

    static void Create()
    {
        if (File.Exists(ScenePath)) { Debug.Log("[Phase8Scene] 이미 존재 — 덮어쓰지 않음: " + ScenePath); EnsureBuildScene(); return; }
        Directory.CreateDirectory("Assets/Prefabs/ResearchExperiment"); AssetDatabase.Refresh();
        res = new DefaultControls.Resources
        {
            standard = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd"), background = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd"),
            inputField = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"), knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd"),
            checkmark = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Checkmark.psd"), dropdown = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/DropdownArrow.psd"),
            mask = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UIMask.psd"),
        };
        var itemPrefab = CreateEntityPrefab();

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var cam = new GameObject("Main Camera", typeof(Camera)); cam.tag = "MainCamera"; var cm = cam.GetComponent<Camera>(); cm.clearFlags = CameraClearFlags.SolidColor; cm.backgroundColor = new Color(0.1f, 0.11f, 0.13f);
        var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        var systems = new GameObject("Systems"); var world = new GameObject("World");
        var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = canvasGo.GetComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasGo.GetComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; scaler.referenceResolution = new Vector2(1920, 1080); scaler.matchWidthOrHeight = 0.5f;

        var ctl = new GameObject("ExperimentController").AddComponent<ExperimentController>(); ctl.transform.SetParent(systems.transform);

        // Header
        var header = Panel(canvasGo.transform, "Header", 0, 0.94f, 1, 1f, new Color(0.16f, 0.18f, 0.22f)); HLayout(header, 6);
        ctl.engine = Drop(header, "Engine", "Collection", "OptimizedCollection", "SQLiteNative", "SQLiteORM", "LiteDB");
        ctl.shape = Drop(header, "Shape", "Relational", "Document", "Sparse");
        ctl.scale = Drop(header, "Scale", "S100", "S1K");
        ctl.complexity = Drop(header, "Complexity", "C3_High", "C2_Mid", "C1_Low");
        ctl.strategy = Drop(header, "HistoryStrategy", "None", "CSharpDeepCopy", "CSharpCommand", "CSharpDelta", "SQLiteSnapshot", "SQLiteChangeLog", "LiteDbHistory");
        ctl.open = Btn(header, "Open"); ctl.reset = Btn(header, "Reset"); ctl.pause = Btn(header, "Pause"); ctl.step = Btn(header, "Step"); ctl.playBtn = Btn(header, "Play"); ctl.replay = Btn(header, "Replay");

        // Game
        var game = Panel(canvasGo.transform, "GamePanel", 0, 0.30f, 0.5f, 0.94f, new Color(0.12f, 0.2f, 0.14f));
        var worldRoot = Panel(game.transform, "WorldViewport", 0.02f, 0.02f, 0.98f, 0.98f, new Color(0.1f, 0.14f, 0.1f)); ctl.worldRoot = worldRoot.GetComponent<RectTransform>();
        ctl.entityViewPrefab = itemPrefab;

        var details = Panel(canvasGo.transform, "DetailsPanel", 0.5f, 0.62f, 1, 0.94f, new Color(0.18f, 0.18f, 0.2f)); VLayout(details, 4);
        ctl.entityInfo = Txt(details, "EntityInfo", "Entity 선택", 20); ctl.inventoryInfo = Txt(details, "InventoryInfo", "인벤토리", 18);
        var actions = Row(details, "Actions"); ctl.attack = Btn(actions, "Attack(H02)"); ctl.acquire = Btn(actions, "Acquire(C03)"); ctl.consume = Btn(actions, "Consume(C04)"); ctl.equip = Btn(actions, "Equip(C05)"); ctl.quest = Btn(actions, "Quest(C08)");
        var history = Panel(canvasGo.transform, "HistoryPanel", 0.5f, 0.45f, 1, 0.62f, new Color(0.2f, 0.18f, 0.18f)); VLayout(history, 4);
        var h1 = Row(history, "Tx"); ctl.begin = Btn(h1, "Begin"); ctl.commit = Btn(h1, "Commit"); ctl.rollback = Btn(h1, "Rollback"); ctl.failTurn = Btn(h1, "FailTurn");
        var h2 = Row(history, "History"); ctl.undo = Btn(h2, "Undo"); ctl.redo = Btn(h2, "Redo"); ctl.save = Btn(h2, "Save(StateOnly)"); ctl.load = Btn(h2, "Load"); ctl.saveHistory = Btn(h2, "Save(WithHistory)"); ctl.loadHistory = Btn(h2, "LoadHistory");

        // Monitor
        var monitor = Panel(canvasGo.transform, "MonitorPanel", 0, 0.06f, 0.5f, 0.30f, new Color(0.14f, 0.14f, 0.18f)); VLayout(monitor, 2);
        ctl.monitorText = Txt(monitor, "Monitor", "Session", 16); ctl.traceText = Txt(monitor, "Trace", "Trace", 14); ctl.perfText = Txt(monitor, "Perf", "Perf", 16); ctl.refreshDb = Btn(monitor, "Refresh DB view (On-demand)");

        // Benchmark
        var bench = Panel(canvasGo.transform, "BenchmarkPanel", 0.5f, 0.06f, 1, 0.45f, new Color(0.16f, 0.2f, 0.2f)); VLayout(bench, 4);
        var b1 = Row(bench, "Selectors"); ctl.studies = Drop(b1, "Studies", "A+B+C", "A", "B", "C"); ctl.mode = Drop(b1, "Mode", "VerifyAndMeasure", "Verify", "Measure"); ctl.profile = Drop(b1, "Profile", "Smoke", "Quick", "Coverage");
        var b2 = Row(bench, "Buttons"); ctl.run = Btn(b2, "Run"); ctl.cancel = Btn(b2, "Cancel"); ctl.exportResults = Btn(b2, "Export Results");
        ctl.progressText = Txt(bench, "Progress", "진행률", 16); ctl.resultText = Txt(bench, "Result", "결과", 16);

        var statusBar = Panel(canvasGo.transform, "StatusBar", 0, 0, 1, 0.06f, new Color(0.1f, 0.1f, 0.12f)); ctl.status = Txt(statusBar, "Status", "준비", 18); Stretch(ctl.status.rectTransform);
        AddResearchTools(ctl, canvasGo);
        world.transform.SetParent(null);

        Directory.CreateDirectory("Assets/00.Scenes");
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.Refresh();
        EnsureBuildScene();
        Debug.Log("[Phase8Scene] 생성 완료: " + ScenePath);
    }

    [MenuItem("Research/Phase 8/Add research tools")]
    public static void UpgradeBatch()
    {
        int code = 0;
        try
        {
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var ctl = UnityEngine.Object.FindFirstObjectByType<ExperimentController>();
            if (ctl.toolsPanel == null)
            {
                res = new DefaultControls.Resources { standard = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd"), background = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd"), inputField = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"), checkmark = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Checkmark.psd"), dropdown = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/DropdownArrow.psd") };
                AddResearchTools(ctl, UnityEngine.Object.FindFirstObjectByType<Canvas>().gameObject); EditorSceneManager.MarkSceneDirty(scene); EditorSceneManager.SaveScene(scene);
            }
        }
        catch(Exception ex) { Debug.LogError(ex); code=2; }
        if(Application.isBatchMode) EditorApplication.Exit(code);
    }
    static InputField Input(GameObject parent, string name)
    {
        var go = DefaultControls.CreateInputField(res); go.name = name; go.transform.SetParent(parent.transform,false); go.AddComponent<LayoutElement>().minHeight = 36;
        var input = go.GetComponent<InputField>(); ((Text)input.placeholder).text = name; return input;
    }
    static void AddResearchTools(ExperimentController ctl, GameObject canvas)
    {
        ctl.toolsButton = Btn(ctl.refreshDb.transform.parent.gameObject,"Master / DB / Paths");
        var panel = Panel(canvas.transform,"ResearchTools",0.04f,0.06f,0.96f,0.94f,new Color(.12f,.15f,.20f,1)); ctl.toolsPanel=panel; VLayout(panel,5);
        var paths = Row(panel,"Paths"); ctl.dataPath=Input(paths,"Data root (StreamingAssets)"); ctl.reportPath=Input(paths,"Report root"); ctl.savePath=Input(paths,"Save directory"); ctl.dataVersion=Drop(paths,"Benchmark data version","V2","V1","Both"); ctl.closeTools=Btn(paths,"Close");
        var master = Row(panel,"Master query"); ctl.masterEngine=Drop(master,"Master engine","SQLiteNative","SQLiteORM","LiteDB"); ctl.masterCase=Drop(master,"Query","A-02","A-03","A-04","A-05","A-06","A-07","A-08","A-09"); ctl.masterKey=Input(master,"Optional key"); ctl.masterLoad=Btn(master,"Load master"); ctl.masterQuery=Btn(master,"Query");
        ctl.masterOutput=Txt(panel,"MasterResult","Master result",16);
        var db=Row(panel,"Live DB"); ctl.dbModel=Drop(db,"Model","Open session"); ctl.dbPrev=Btn(db,"Previous"); ctl.dbNext=Btn(db,"Next"); ctl.dbRead=Btn(db,"Read live page"); var tog=DefaultControls.CreateToggle(res); tog.transform.SetParent(db.transform,false); tog.GetComponentInChildren<Text>().text="Auto monitor"; ctl.autoMonitor=tog.GetComponent<Toggle>();
        var hot=Row(panel,"Atomic hot operations"); ctl.batchMove=Btn(hot,"H08 Batch Move"); ctl.damageStatus=Btn(hot,"H10 Damage + Status");
        ctl.dbOutput=Txt(panel,"DbRows","Live DB rows",16); panel.SetActive(false);
    }

    static void EnsureBuildScene()
    {
        var scenes = EditorBuildSettings.scenes.ToList();
        if (scenes.All(s => s.path != ScenePath)) { scenes.Add(new EditorBuildSettingsScene(ScenePath, true)); EditorBuildSettings.scenes = scenes.ToArray(); Debug.Log("[Phase8Scene] Build Settings에 씬 추가"); }
    }

    // ---------------- helpers ----------------

    static EntityViewItem CreateEntityPrefab()
    {
        if (File.Exists(PrefabPath)) return AssetDatabase.LoadAssetAtPath<EntityViewItem>(PrefabPath);
        var root = DefaultControls.CreateButton(res); root.name = "EntityView"; var rt = (RectTransform)root.transform; rt.sizeDelta = new Vector2(78, 54);
        var label = root.GetComponentInChildren<Text>(); label.fontSize = 13; label.color = Color.black; label.text = "id\nhp";
        var item = root.AddComponent<EntityViewItem>(); item.body = root.GetComponent<Image>(); item.label = label; item.select = root.GetComponent<Button>();
        var bar = DefaultControls.CreateSlider(res); bar.name = "HpBar"; bar.transform.SetParent(root.transform, false); var brt = (RectTransform)bar.transform;
        brt.anchorMin = new Vector2(0, 0); brt.anchorMax = new Vector2(1, 0); brt.pivot = new Vector2(0.5f, 0); brt.sizeDelta = new Vector2(0, 8); brt.anchoredPosition = Vector2.zero;
        var sl = bar.GetComponent<Slider>(); sl.interactable = false; item.hpBar = sl;
        var anchor = (RectTransform)root.transform; anchor.anchorMin = anchor.anchorMax = new Vector2(0.5f, 0.5f);
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath); UnityEngine.Object.DestroyImmediate(root);
        return prefab.GetComponent<EntityViewItem>();
    }

    static GameObject Panel(Transform parent, string name, float x0, float y0, float x1, float y1, Color color)
    {
        var go = DefaultControls.CreatePanel(res); go.name = name; go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform; rt.anchorMin = new Vector2(x0, y0); rt.anchorMax = new Vector2(x1, y1); rt.offsetMin = rt.offsetMax = Vector2.zero;
        go.GetComponent<Image>().color = color; return go;
    }

    static void Stretch(RectTransform rt) { rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = new Vector2(8, 2); rt.offsetMax = new Vector2(-8, -2); }

    static void HLayout(GameObject go, float spacing) { var l = go.AddComponent<HorizontalLayoutGroup>(); l.spacing = spacing; l.padding = new RectOffset(6, 6, 6, 6); l.childControlWidth = l.childControlHeight = true; l.childForceExpandWidth = l.childForceExpandHeight = true; }
    static void VLayout(GameObject go, float spacing) { var l = go.AddComponent<VerticalLayoutGroup>(); l.spacing = spacing; l.padding = new RectOffset(6, 6, 6, 6); l.childControlWidth = l.childControlHeight = true; l.childForceExpandWidth = true; l.childForceExpandHeight = false; }

    static GameObject Row(GameObject parent, string name)
    {
        var go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent.transform, false); HLayout(go, 4);
        go.AddComponent<LayoutElement>().minHeight = 40; return go;
    }

    static Button Btn(GameObject parent, string text)
    {
        var go = DefaultControls.CreateButton(res); go.name = "Btn_" + text; go.transform.SetParent(parent.transform, false);
        var t = go.GetComponentInChildren<Text>(); t.text = text; t.fontSize = 16; go.AddComponent<LayoutElement>().minHeight = 36; return go.GetComponent<Button>();
    }

    static Dropdown Drop(GameObject parent, string name, params string[] options)
    {
        var go = DefaultControls.CreateDropdown(res); go.name = "Dd_" + name; go.transform.SetParent(parent.transform, false);
        var d = go.GetComponent<Dropdown>(); d.ClearOptions(); d.AddOptions(options.ToList()); go.AddComponent<LayoutElement>().minHeight = 36; return d;
    }

    static Text Txt(GameObject parent, string name, string text, int size)
    {
        var go = DefaultControls.CreateText(res); go.name = name; go.transform.SetParent(parent.transform, false);
        var t = go.GetComponent<Text>(); t.text = text; t.fontSize = size; t.color = Color.white; t.alignment = TextAnchor.UpperLeft; t.horizontalOverflow = HorizontalWrapMode.Wrap; t.verticalOverflow = VerticalWrapMode.Truncate;
        var le = go.AddComponent<LayoutElement>(); le.minHeight = size * 2.2f; le.flexibleHeight = 1; return t;
    }
}
