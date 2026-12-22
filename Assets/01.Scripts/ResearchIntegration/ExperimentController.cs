using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchC;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using SQLiteMemoryEngine.ResearchIntegration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// 최종 통합 실험 씬(ResearchExperiment.unity)의 컨트롤러. 모든 UI 참조는 씬에서 Inspector로 연결한다(런타임에 UI를 만들지 않는다).
/// 게임 화면의 값은 PlaySession(실제 DB/컬렉션 세션)의 반환값이다. 벤치마크는 배경 스레드의 ExperimentRunner가 수행하며 같은 Writer로 내보낸다.
/// 명령줄에 -sme8Mode(Verify|Measure|VerifyAndMeasure)가 있으면 UI 없이 같은 Runner를 실행하고 Application.Quit(exitCode)로 종료한다.
/// </summary>
public sealed class ExperimentController : MonoBehaviour
{
    [Header("Selection")]
    public Dropdown engine, shape, scale, complexity, strategy;
    public Button open, reset, pause, step, playBtn, replay;
    [Header("Game")]
    public RectTransform worldRoot;
    public EntityViewItem entityViewPrefab;
    public Text entityInfo, inventoryInfo;
    public Button attack, acquire, consume, equip, quest, failTurn, undo, redo, begin, commit, rollback, save, load, saveHistory, loadHistory;
    [Header("Monitor")]
    public Text monitorText, traceText, perfText;
    public Button refreshDb;
    [Header("Benchmark")]
    public Dropdown profile, studies, mode;
    public Button run, cancel, exportResults;
    public Text progressText, resultText;
    [Header("Status")]
    public Text status;

    [Header("Research tools")]
    public GameObject toolsPanel;
    public Button toolsButton, closeTools, masterLoad, masterQuery, dbPrev, dbNext, dbRead, batchMove, damageStatus;
    public Dropdown masterEngine, masterCase, dbModel, dataVersion;
    public InputField dataPath, reportPath, masterKey, savePath;
    public Toggle autoMonitor;
    public Text masterOutput, dbOutput;
    int dbOffset; float nextMonitor;
    ExperimentData data; DataSetContext ds; PlaySession play; int selected;
    readonly List<EntityViewItem> views = new List<EntityViewItem>();
    List<TraceCommand[]> autoTicks; int autoIndex; bool playing; float nextAuto; string lastSaveDir, lastSaveMode;
    string lastHash = "", lastReplay = "";
    float frameMsAvg; int framesOverBudget; long frames; float nextProcessSample; long workingSetMb,privateMb;

    // 벤치마크
    Thread benchThread; ExperimentRunner runner; volatile string benchProgress = ""; volatile string benchDone; volatile bool benchRunning;

    string DataRoot => dataPath != null && !string.IsNullOrWhiteSpace(dataPath.text) ? dataPath.text : !string.IsNullOrEmpty(cliDataRoot) ? cliDataRoot : Application.streamingAssetsPath;
    string cliDataRoot, cliReportRoot;
    string ReportRoot => reportPath != null && !string.IsNullOrWhiteSpace(reportPath.text) ? reportPath.text : !string.IsNullOrEmpty(cliReportRoot) ? cliReportRoot : Path.Combine(Application.persistentDataPath, "ResearchExperiments");

    void Awake()
    {
        void B(Button b, UnityEngine.Events.UnityAction a) { if (b != null) b.onClick.AddListener(a); }
        B(open, OpenSession); B(reset, ResetSession); B(pause, () => playing = false); B(step, StepAuto); B(playBtn, () => playing = session()); B(replay, ReplayTrace);
        B(attack, () => UserTurn("Attack", PlaySession.Damage(selected, 1))); B(failTurn, FailTurn);
        B(acquire, () => Cold("Acquire", ColdOp.C03, play?.Keys.Owner ?? 0, play?.Keys.Consumable ?? 0, 1));
        B(consume, () => Cold("Consume", ColdOp.C04, play?.Keys.Owner ?? 0, play?.Keys.NextInventory ?? 0, 1));
        B(equip, () => { if (play == null || ds == null) return; if (!ColdOps.IsSupported(ColdOp.C05, ds.Complexity)) { SetStatus($"C05는 {ds.Complexity}에서 지원하지 않음 — 거부"); return; } UserTurn("Equip", PlaySession.Cold(ColdOp.C03, play.Keys.Owner, play.Keys.Weapon, 1), PlaySession.Cold(ColdOp.C05, play.Keys.Owner, (int)SlotType.MainHand, play.World.NextInventory)); });
        B(quest, () => Cold("Quest", ColdOp.C08, play?.Keys.QuestEntity ?? 0, play?.Keys.QuestId ?? 0, play?.Keys.QuestRequired ?? 1));
        B(undo, () => Move(play?.Undo(), "Undo")); B(redo, () => Move(play?.Redo(), "Redo"));
        B(begin, ManualBegin); B(commit, ManualCommit); B(rollback, ManualRollback);
        B(save, () => SaveGame(false)); B(saveHistory, () => SaveGame(true)); B(load, () => LoadGame(false)); B(loadHistory, () => LoadGame(true));
        B(refreshDb, RefreshMonitor); B(toolsButton, () => { toolsPanel.SetActive(true); RefreshModels(); }); B(closeTools, () => toolsPanel.SetActive(false));
        B(batchMove, () => AtomicHot(HotOp.H08)); B(damageStatus, () => AtomicHot(HotOp.H10));
        B(masterLoad, () => MasterBrowse(true)); B(masterQuery, () => MasterBrowse(false));
        B(dbPrev, () => { dbOffset = Math.Max(0, dbOffset - 10); ReadDb(); }); B(dbNext, () => { dbOffset += 10; ReadDb(); }); B(dbRead, ReadDb);
        if(profile!=null && !profile.options.Any(x=>x.text=="Research"))profile.AddOptions(new List<string>{"Research"});
        if(masterEngine!=null && !masterEngine.options.Any(x=>x.text=="RocksDB"))masterEngine.AddOptions(new List<string>{"RocksDB"});
        if(masterCase!=null)masterCase.AddOptions(new List<string>{"V1-A","V1-B","V1-C","V1-D"});
        if (dbModel != null) dbModel.onValueChanged.AddListener(_ => { dbOffset = 0; ReadDb(); }); B(run, RunBenchmark); B(cancel, () => runner?.Cancel()); B(exportResults, ExportResults);
    }

    bool session() => play != null && !play.Disposed;

    void Start()
    {
        Application.runInBackground = true; // Automated checks and the experiment continue without window focus.
        var args = Environment.GetCommandLineArgs();
        try
        {
            var o = ExperimentOptions.Parse(args, out string cliMode);
            cliDataRoot = o.DataRoot; cliReportRoot = o.ReportRoot;
            if (cliMode == "UiSmoke") { StartCoroutine(UiSmoke(o)); return; }
            if (cliMode != "Play") { StartCli(o); return; }
        }
        catch (Exception ex) { Debug.LogError("[Phase8] 인자 오류: " + ex.Message); SetStatus("인자 오류: " + ex.Message); if (Application.isBatchMode) Application.Quit(2); }
        SetStatus($"준비됨. DataRoot={DataRoot}. Open으로 세션을 만드세요.");
    }

    // ---------------- 세션 ----------------

    void OpenSession()
    {
        if (benchRunning) { SetStatus("벤치마크 실행 중에는 세션을 열 수 없음"); return; }
        try
        {
            var sc = (DataScale)Enum.Parse(typeof(DataScale), Pick(scale)); var cx = (DataComplexity)Enum.Parse(typeof(DataComplexity), Pick(complexity));
            string eng = Pick(engine), shp = EngineCatalog.IsCanonical(eng) ? "Canonical" : Pick(shape), strat = Pick(strategy);
            if (strat == "None" || strat == "") strat = null;
            if (strat != null && !CExperiment.StrategySupports(strat, eng, shp)) { SetStatus($"호환되지 않음: {strat}은(는) {eng}/{shp}를 지원하지 않음"); return; }
            if (data == null || data.DataRoot != DataRoot) data = new ExperimentData(DataRoot, Path.Combine(Application.temporaryCachePath, "sme8-play-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            var stores = EngineCatalog.IsCanonical(eng) ? new (V2StorageFormat, DataShape)[0] : new[] { EngineCatalog.StoreOf(eng, shp) };
            ds = data.Open(sc, cx, DistributionProfile.FixedV1, stores);
            var old = play; play = PlaySession.Open(data, ds, eng, shp, strat, 16); old?.Dispose();
            selected = play.ActiveIds.First(); autoTicks = null; autoIndex = 0; playing = false; lastReplay = "";
            RebuildViews(); Refresh(); RefreshModels();
            SetStatus($"열림: {eng}/{shp} {sc}/{cx} 전략={strat ?? "없음"} 데이터셋 {ds.DatasetId} 해시 {ds.InitialHash.Substring(0, 12)} (Entity 총 {ds.Canonical.Runtime.Entities.Count}, 화면 활성 {play.ActiveIds.Length})");
        }
        catch (MissingInputException ex) { SetStatus("Missing: " + ex.Message); }
        catch (Exception ex) { SetStatus("열기 실패: " + ex.GetType().Name + ": " + ex.Message); }
    }

    void ResetSession() { OpenSession(); }

    static string Pick(Dropdown d) => d == null || d.options.Count == 0 ? "" : d.options[d.value].text;

    // ---------------- 월드 표시 (세션 반환값만 사용) ----------------

    void RebuildViews()
    {
        foreach (var v in views) if (v != null) Destroy(v.gameObject);
        views.Clear();
        if (play == null || worldRoot == null || entityViewPrefab == null) return;
        foreach (var id in play.ActiveIds) { var v = Instantiate(entityViewPrefab, worldRoot); v.Bind(id, () => { selected = id; Refresh(); }); views.Add(v); }
    }

    void Refresh()
    {
        if (play == null || play.Disposed) return;
        var infos = play.ActiveIds.Select(id => play.Read(id)).ToList();
        float minX = infos.Where(i => i.HasPos).Select(i => i.X).DefaultIfEmpty(0).Min(), maxX = infos.Where(i => i.HasPos).Select(i => i.X).DefaultIfEmpty(1).Max();
        float minY = infos.Where(i => i.HasPos).Select(i => i.Y).DefaultIfEmpty(0).Min(), maxY = infos.Where(i => i.HasPos).Select(i => i.Y).DefaultIfEmpty(1).Max();
        var size = worldRoot != null ? worldRoot.rect.size : new Vector2(600, 400);
        for (int i = 0; i < infos.Count && i < views.Count; i++)
        {
            float nx = maxX > minX ? (infos[i].X - minX) / (maxX - minX) : 0.5f, ny = maxY > minY ? (infos[i].Y - minY) / (maxY - minY) : 0.5f;
            views[i].Show(infos[i], infos[i].EntityId == selected, new Vector2((nx - 0.5f) * size.x * 0.9f, (ny - 0.5f) * size.y * 0.9f));
        }
        var sel = play.Read(selected); var w = play.World;
        if (entityInfo != null) entityInfo.text = sel.Found ? $"Entity {sel.EntityId} Lv{sel.Level}  HP {sel.Hp}/{sel.MaxHp}  MP {sel.Mp}/{sel.MaxMp}  ATK {sel.Attack} DEF {sel.Defense}  {(sel.Alive ? "Alive" : "Dead")}\n좌표 ({sel.X:F2}, {sel.Y:F2})" : $"Entity {selected}: 없음";
        if (inventoryInfo != null) { var inv = play.Inventory(play.Keys.Owner); inventoryInfo.text = $"Owner {play.Keys.Owner} 인벤토리 C01 반환 {(inv.Length > 0 ? "status=" + inv[0] : "없음")} 항목수 {inv[1]} (복잡도 {ds.Complexity})"; }
        RefreshMonitor();
    }

    void RefreshMonitor()
    {
        if (play == null || play.Disposed || monitorText == null) return;
        var w = play.World; var sb = new StringBuilder();
        sb.AppendLine($"Session {play.SessionId}  {play.Engine}/{play.Shape}  전략 {(string.IsNullOrEmpty(play.Strategy) ? "없음" : play.Strategy)}  Tick {w.Tick} Turn {w.Turn} (Int64/UInt64 {w.Random})");
        sb.AppendLine($"InTick(미커밋 열림) {play.InTick}  Poisoned {play.Poisoned}");
        if (play.History != null) { var h = play.History.History; sb.AppendLine($"History 현재ID {h.Current.Id} Cursor {h.Cursor} Count {h.Count} Redo가능 {h.CanRedo} 다음ID {h.NextCheckpointId}"); }
        sb.AppendLine($"상태 해시(On-demand) {(lastHash.Length > 12 ? lastHash.Substring(0, 12) : lastHash)}  재생 검증 {lastReplay}");
        sb.AppendLine($"Trace {play.Trace.Count}건, SHA-256 {play.TraceSha256().Substring(0, 12)} ({PlaySession.TraceVersion})");
        monitorText.text = sb.ToString();
        if (traceText != null) traceText.text = string.Join("\n", play.Trace.Skip(Math.Max(0, play.Trace.Count - 20)).Select(t => $"#{t.Seq} t{t.Tick}/T{t.Turn} {t.Label} {(t.Committed ? "OK" : "FAIL " + t.Error)} [{t.CommandText}] {t.TurnMs:F2}ms"));
    }

    void RefreshModels()
    {
        if (dbModel == null || !(play?.Session is ILiveInspector inspector)) return;
        string previous = Pick(dbModel); dbModel.ClearOptions(); dbModel.AddOptions(inspector.Models().ToList());
        int index = dbModel.options.FindIndex(x => x.text == previous); dbModel.SetValueWithoutNotify(Math.Max(0,index)); dbOffset = 0; ReadDb();
    }
    void ReadDb()
    {
        if (dbOutput == null || benchRunning || !(play?.Session is ILiveInspector inspector)) return;
        try { dbOutput.text = $"{play.SessionId} | Tick {play.World.Tick} | {(play.InTick ? "Uncommitted" : "Committed")}\n" + inspector.Page(Pick(dbModel), dbOffset, 10); }
        catch (Exception ex) { dbOutput.text = ex.Message; }
    }
    void AtomicHot(HotOp op)
    {
        try { if (play == null) throw new InvalidOperationException("Open first"); var rec=play.AtomicHot(op); SetStatus(rec.Label + " " + string.Join(",",rec.Statuses)); Refresh(); }
        catch(Exception ex) { SetStatus(ex.Message); }
    }
    void MasterBrowse(bool loadAll)
    {
        if (benchRunning || masterOutput == null) return;
        try
        {
            var sc = (DataScale)Enum.Parse(typeof(DataScale), Pick(scale)); var cx = (DataComplexity)Enum.Parse(typeof(DataComplexity), Pick(complexity));
            string eng = Pick(masterEngine); var shp = (DataShape)Enum.Parse(typeof(DataShape), Pick(shape));
            var d = new ExperimentData(DataRoot, Path.Combine(Application.temporaryCachePath, "sme8-master-" + Guid.NewGuid().ToString("N")));
            if (Pick(dataVersion)=="V1" || Pick(masterCase).StartsWith("V1-"))
            { masterOutput.text=V1Experiment.Browse(d,sc,cx,shp,eng,Pick(masterCase).StartsWith("V1-")?Pick(masterCase):"V1-A",loadAll); return; }
            var store = EngineCatalog.StoreOf(eng, shp.ToString()); var dataset = d.Open(sc, cx, DistributionProfile.FixedV1, new[] { store });
            string path = dataset.PathOf(store.Item1, store.Item2);
            if (loadAll)
            {
                var loaded = new SQLiteMemoryEngine.ResearchA.MasterLoader(eng, shp).LoadData(path);
                var errors = SQLiteMemoryEngine.ResearchA.MasterLoadCheck.Verify(loaded, dataset.Canonical, out string hash);
                masterOutput.text = $"Loaded {loaded.TotalCount} records | SHA-256 {hash} | issues {errors.Count}"; return;
            }
            var q = SQLiteMemoryEngine.ResearchA.MCases.Build(dataset.Canonical.Master, cx).FirstOrDefault(x => x.Id == Pick(masterCase));
            if (q == null) throw new NotSupportedException("해당 Complexity에서 지원하지 않음");
            if (int.TryParse(masterKey.text, out int key)) q.K1 = key;
            using (var backend = SQLiteMemoryEngine.ResearchA.MasterEngines.Open(eng, shp, path))
            {
                var actual = backend.Run(q); var expected = SQLiteMemoryEngine.ResearchA.MReference.Run(dataset.Canonical.Master, q);
                var diff = SQLiteMemoryEngine.ResearchA.MStrict.Compare(expected, actual);
                masterOutput.text = $"{q.Id} {q.Label} | {actual.Rows.Count} rows | {(diff ?? "Pass")}\n" + string.Join(" | ", actual.Cols.Select(c => c.Name + ":" + c.Type)) + "\n" + string.Join("\n", actual.Rows.Take(10).Select(row => Newtonsoft.Json.JsonConvert.SerializeObject(row)));
            }
        }
        catch (Exception ex) { masterOutput.text = ex.Message; }
    }

    // ---------------- 명령 ----------------

    void UserTurn(string label, params TraceCommand[] cmds)
    {
        if (play == null || play.Disposed) { SetStatus("먼저 Open"); return; }
        if (play.Poisoned) { SetStatus("이력 기록 실패로 무효화된 세션 — Reset 또는 저장에서 Load 하세요"); return; }
        var rec = play.InTick ? play.ManualCommand(label, cmds) : play.ExecuteTurn(label, cmds);
        SetStatus(rec.Committed ? $"{label} 성공: 상태 {string.Join(",", rec.Statuses)} ({rec.TurnMs:F2}ms)" : $"{label} 실패/거부: {rec.Error}");
        Refresh();
    }

    void Cold(string label, ColdOp op, int entity, int a, int b)
    {
        if (play != null && !ColdOps.IsSupported(op, ds.Complexity)) { SetStatus($"{op}는 {ds.Complexity}에서 지원하지 않음 — 거부"); return; }
        UserTurn(label, PlaySession.Cold(op, entity, a, b));
    }

    void FailTurn()
    {
        if (play == null) return;
        var rec = play.ExecuteTurn("강제 실패", new[] { PlaySession.Move(selected, play.Read(selected).X + 1f, play.Read(selected).Y + 1f), PlaySession.Damage(selected, 1) }, forceFailAfter: 1);
        SetStatus(rec.Committed ? "강제 실패가 커밋됨(비정상)" : "강제 실패 → 롤백됨: " + rec.Error); Refresh();
    }

    void Move(MoveResult? m, string what) { SetStatus($"{what}: {m}"); Refresh(); }

    void ManualBegin() { if (play == null) return; try { if (play.History != null) { SetStatus("이력 전략 세션은 RunTurn 경계만 사용"); return; } play.ManualBoundary("Begin"); SetStatus("틱 열림 (미커밋). 아래 명령은 Commit/Rollback 전까지 미커밋"); } catch (Exception ex) { SetStatus(ex.Message); } RefreshMonitor(); }
    void ManualCommit() { if (play == null) return; try { play.ManualBoundary("Commit"); SetStatus("Commit"); } catch (Exception ex) { SetStatus(ex.Message); } Refresh(); }
    void ManualRollback() { if (play == null) return; try { play.ManualBoundary("Rollback"); SetStatus("Rollback — 미커밋 변경 취소"); } catch (Exception ex) { SetStatus(ex.Message); } Refresh(); }

    // ---------------- 자동 재생 / 재생 검증 ----------------

    void StepAuto()
    {
        if (play == null || play.Disposed) return;
        if (autoTicks == null) autoTicks = MixedTraceGenerator.Generate(ds.Canonical, new MixedProfile { CommandsPerTick = 20 }, 64, 1).Ticks.ToList();
        if (autoIndex >= autoTicks.Count) { SetStatus("자동 훈련 Trace 끝"); playing = false; return; }
        UserTurn("Mixed#" + autoIndex, autoTicks[autoIndex++]);
    }

    void ReplayTrace()
    {
        if (play == null || play.Trace.Count == 0) { SetStatus("재생할 Trace 없음"); return; }
        if (play.InTick) { SetStatus("열린 틱에서는 해시 확인/재생 불가 (Commit/Rollback 먼저)"); return; }
        string eng = play.Engine == "Collection" ? "SQLiteNative" : "Collection"; string shp = eng == "Collection" ? "Canonical" : "Relational";
        try
        {
            if (eng == "SQLiteNative") data.Open(ds.Scale, ds.Complexity, DistributionProfile.FixedV1, new[] { EngineCatalog.StoreOf(eng, shp) });
            string err = play.Replay(eng, shp, out string h); lastHash = play.StateHash(out _);
            lastReplay = err == null ? (h == lastHash ? $"일치 ({eng}/{shp})" : $"최종 해시 불일치 ({eng}/{shp})") : err;
            SetStatus("재생 검증: " + lastReplay);
        }
        catch (Exception ex) { lastReplay = "예외 " + ex.Message; SetStatus(lastReplay); }
        RefreshMonitor();
    }

    // ---------------- 저장 / 불러오기 ----------------

    void SaveGame(bool withHistory)
    {
        if (play == null) return;
        try
        {
            string root = Path.Combine(Application.persistentDataPath, "ResearchSaves");
            lastSaveDir = play.Save(root, withHistory, out lastHash); lastSaveMode = withHistory ? "WithHistory" : "StateOnly"; if (savePath != null) savePath.text = lastSaveDir;
            SetStatus($"저장({lastSaveMode}): {lastSaveDir} 해시 {lastHash.Substring(0, 12)}");
        }
        catch (Exception ex) { SetStatus("저장 실패: " + ex.Message); }
        RefreshMonitor();
    }

    void LoadGame(bool withHistory)
    {
        if (savePath != null && !string.IsNullOrWhiteSpace(savePath.text)) lastSaveDir = savePath.text;
        if (play == null || lastSaveDir == null) { SetStatus("불러올 저장 없음"); return; }
        if (play.InTick) { SetStatus("열린 틱에서는 불러올 수 없음"); return; }
        try
        {
            var next = PlaySession.Load(data, ds, play, lastSaveDir, withHistory);   // 검증 실패 시 예외 — 현재 세션 유지
            var old = play; play = next; old.Dispose(); selected = play.ActiveIds.First(); RebuildViews(); Refresh();
            SetStatus($"새 세션으로 불러옴({(withHistory ? "WithHistory" : "StateOnly")}): 해시 {play.StateHash(out _).Substring(0, 12)}");
        }
        catch (Exception ex) { SetStatus("불러오기 실패(현재 세션 유지): " + ex.Message); }
    }

    // ---------------- 벤치마크 (배경 스레드, Writer 공용) ----------------

    ExperimentOptions BenchOptions()
    {
        var o = new ExperimentOptions { DataRoot = DataRoot, ReportRoot = ReportRoot, Profile = Pick(profile) is string p && p.Length > 0 ? p : "Smoke", Mode = Pick(mode) is string m && m.Length > 0 ? m : "VerifyAndMeasure", BudgetSeconds = 300 };
        if (dataVersion != null) o.DataVersion = Pick(dataVersion);
        if(o.Profile=="Research") { o.Scales.Add(Pick(scale)); o.Complexities.Add(Pick(complexity)); }
        string st = Pick(studies); o.Studies = st == "A+B+C" || st == "" ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "B", "C" } : new HashSet<string>(StringComparer.OrdinalIgnoreCase) { st };
        return o;
    }

    void RunBenchmark()
    {
        if (benchRunning) return;
        try
        {
            var o = BenchOptions(); var plan = ExperimentPlanner.Build(o);
            if (resultText != null) resultText.text = $"계획 {plan.Rows.Count}행 (A {plan.Rows.Count(r => r.Study == "A")} / B {plan.Rows.Count(r => r.Study == "B")} / C {plan.Rows.Count(r => r.Study == "C")}) PlanHash {plan.PlanHash.Substring(0, 12)}\n출력 {o.ReportRoot}";
            StartRunner(o, plan, false);
        }
        catch (Exception ex) { SetStatus("계획 오류: " + ex.Message); }
    }

    void StartRunner(ExperimentOptions o, ExperimentPlan plan, bool quitWhenDone)
    {
        play?.Dispose(); play = null;   // 벤치마크 중에는 플레이 세션을 닫고 UI 관찰을 잠근다
        var env = RunEnvironment.Capture();
        runner = new ExperimentRunner(plan, o, env) { Progress = p => benchProgress = p.ToString() };
        benchRunning = true; benchDone = null;
        benchThread = new Thread(() =>
        {
            int code = 2;
            try { code = runner.Run(); var audit = ResultAuditor.Audit(runner.RunDir); if (audit.Count > 0) code = 1; benchDone = $"종료 코드 {code}, 독립 검산 {(audit.Count == 0 ? "통과" : "실패 " + audit.Count)}\n{runner.RunDir}"; }
            catch (Exception ex) { benchDone = "오류: " + ex.Message; code = 2; }
            finally { exitCode = code; benchRunning = false; }
            if (quitWhenDone) quitRequested = true;
        }) { IsBackground = false, Name = "sme8-runner" };
        benchThread.Start();
    }

    volatile int exitCode; volatile bool quitRequested;

    void ExportResults()
    {
        if (runner == null || runner.RunDir == null)
        {
            if(play == null || play.InTick) { SetStatus("내보낼 완료 Run 또는 커밋된 Play Trace가 없음"); return; }
            try
            {
                string root=ExperimentRunner.ValidateOutput(ReportRoot,DataRoot); Directory.CreateDirectory(root);
                string file=Path.Combine(root,"play-"+play.SessionId+"-"+Guid.NewGuid().ToString("N")+".json");
                var payload=new { Version=PlaySession.TraceVersion,play.Dataset.DatasetId,play.Dataset.InitialHash,play.Engine,play.Shape,play.Strategy,FinalHash=play.StateHash(out _),TraceHash=play.TraceSha256(),Records=play.Trace.Select(t=>new {t.Seq,t.Tick,t.Turn,t.Kind,t.Label,t.Committed,t.Error,t.TraceHash,t.ForceFailAfter,t.Commands,t.Results,t.Statuses,t.CheckpointHash,t.ArtifactPath,t.AtomicCommand,BatchIds=t.AtomicWorkload?.BatchIds,BatchX=t.AtomicWorkload?.BatchX,BatchY=t.AtomicWorkload?.BatchY}) };
                ExperimentWriter.AtomicWrite(file,Newtonsoft.Json.JsonConvert.SerializeObject(payload,Newtonsoft.Json.Formatting.Indented));SetStatus("Play Trace: "+file);
            } catch(Exception ex) { SetStatus("Trace Export: "+ex.Message); }
            return;
        }
        if (benchRunning) { SetStatus("Run 완료 후 Export"); return; }
        try
        {
            var errors=ResultAuditor.Audit(runner.RunDir); if(errors.Count>0)throw new IOException("결과 검산 실패");
            var root=ExperimentRunner.ValidateOutput(ReportRoot,DataRoot);
            string dest=Path.Combine(root,Path.GetFileName(runner.RunDir));
            if (!string.Equals(Path.GetFullPath(dest),Path.GetFullPath(runner.RunDir),StringComparison.OrdinalIgnoreCase))
            {
                if(Directory.Exists(dest))throw new IOException("출력에 같은 Run이 존재함");
                foreach(string file in Directory.GetFiles(runner.RunDir,"*",SearchOption.AllDirectories))
                { string target=Path.Combine(dest,file.Substring(runner.RunDir.Length+1)); Directory.CreateDirectory(Path.GetDirectoryName(target)); File.Copy(file,target); }
                if(ResultAuditor.Audit(dest).Count>0)throw new IOException("내보낸 결과 검산 실패");
            }
            SetStatus("검산된 연구 결과: "+dest);
        }
        catch(Exception ex) { SetStatus("Export: "+ex.Message); }
    }

    void StartCli(ExperimentOptions o)
    {
        try
        {
            if (string.IsNullOrEmpty(o.DataRoot)) o.DataRoot = Application.streamingAssetsPath;
            if (string.IsNullOrEmpty(o.ReportRoot)) o.ReportRoot = Path.Combine(Application.persistentDataPath, "ResearchExperiments");
            var selfErrors = ExperimentSelfTest.Run(Path.Combine(Application.temporaryCachePath, "sme8-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
            Debug.Log($"[Phase8] Player SelfTest {(selfErrors.Count == 0 ? "통과" : "실패 " + selfErrors.Count)}");
            foreach (var e in selfErrors) Debug.LogError("[Phase8] " + e);
            var plan = ExperimentPlanner.Build(o);
            Debug.Log($"[Phase8] Player 자동 실행: 계획 {plan.Rows.Count}행 PlanHash {plan.PlanHash.Substring(0, 12)} {Application.platform} {(Application.isEditor ? "Editor" : "Player")}");
            StartRunner(o, plan, true);
            selfFail = selfErrors.Count;
        }
        catch (Exception ex) { Debug.LogError("[Phase8] CLI 오류: " + ex); exitCode = 2; quitRequested = true; }
    }

    int selfFail;

    // ---------------- UI 직접 조작 스모크 (Player 증적) ----------------
    // Inspector에 연결된 실제 Dropdown/Button의 onClick을 순서대로 호출한다. 키 입력·마우스 대신 같은 핸들러를 통과하는 결정론적 경로다.

    static void SetDrop(Dropdown d, string text) { int i = d.options.FindIndex(x => x.text == text); if (i < 0) throw new InvalidOperationException("드롭다운 항목 없음: " + text); d.value = i; }

    System.Collections.IEnumerator UiSmoke(ExperimentOptions o)
    {
        var steps = new List<Newtonsoft.Json.Linq.JObject>(); int fail = 0;
        string outDir = Path.Combine(string.IsNullOrEmpty(o.ReportRoot) ? Application.persistentDataPath : o.ReportRoot, "ui-smoke-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ"));
        Directory.CreateDirectory(outDir);
        void Rec(string name, bool ok, string detail) { if (!ok) fail++; steps.Add(new Newtonsoft.Json.Linq.JObject { ["Step"] = name, ["Ok"] = ok, ["Detail"] = detail, ["Status"] = status != null ? status.text : "", ["Tick"] = play != null && !play.Disposed ? play.World.Tick : -1L, ["Turn"] = play != null && !play.Disposed ? play.World.Turn : -1L }); Debug.Log($"[UiSmoke] {(ok ? "OK" : "FAIL")} {name}: {detail}"); }
        cliDataRoot = o.DataRoot; cliReportRoot = o.ReportRoot;
        yield return null;
        var configs = new[] { ("Collection", "Canonical", "CSharpDeepCopy"), ("SQLiteNative", "Relational", "SQLiteSnapshot"), ("LiteDB", "Document", "LiteDbHistory"), ("SQLiteNative", "Relational", "None") };
        int n = 0;
        foreach (var (eng, shp, strat) in configs)
        {
            SetDrop(engine, eng); if (shp != "Canonical") SetDrop(shape, shp); SetDrop(scale, "S100"); SetDrop(complexity, "C3_High"); SetDrop(strategy, strat);
            open.onClick.Invoke(); yield return null;
            string tag = $"{eng}/{shp}/{strat}";
            bool opened = play != null && !play.Disposed; Rec(tag + " Open", opened, status != null ? status.text : ""); if (!opened) continue;
            var hashes = new List<string> { play.StateHash(out _) };
            int hp0 = play.Read(selected).Hp; attack.onClick.Invoke(); yield return null;
            int hp1 = play.Read(selected).Hp; hashes.Add(play.StateHash(out _));
            Rec(tag + " Attack(H02)", play.Trace.Count > 0 && play.Trace[play.Trace.Count - 1].Committed && hp1 == Math.Max(0, hp0 - 1), $"HP {hp0}→{hp1}, 해시 변경 {hashes[0] != hashes[1]}");
            string before = play.StateHash(out _); failTurn.onClick.Invoke(); yield return null; string after = play.StateHash(out _);
            Rec(tag + " FailTurn 롤백", !play.Trace[play.Trace.Count - 1].Committed && before == after, $"해시 동일 {before == after}, 사유 {play.Trace[play.Trace.Count - 1].Error}");
            foreach (var (name, btn) in new[] { ("Acquire(C03)", acquire), ("Consume(C04)", consume), ("Equip(C05)", equip), ("Quest(C08)", quest) })
            {
                int seq0 = play.Trace.Count; btn.onClick.Invoke(); yield return null;
                var rec = play.Trace[play.Trace.Count - 1]; Rec(tag + " " + name, play.Trace.Count == seq0 + 1 && rec.Committed && rec.Statuses.All(x => x == ColdCode.Ok), rec.Committed ? "커밋 상태=" + string.Join(",", rec.Statuses) : "거부/롤백: " + rec.Error);
                if (rec.Committed) hashes.Add(play.StateHash(out _));
            }
            if (strat != "None")
            {
                string cur = play.StateHash(out _); undo.onClick.Invoke(); yield return null; string back = play.StateHash(out _);
                redo.onClick.Invoke(); yield return null; string fwd = play.StateHash(out _);
                Rec(tag + " Undo/Redo", back != cur && fwd == cur && hashes.Contains(back), $"Undo 해시 변경 {back != cur}, Redo 복귀 {fwd == cur}");
            }
            else
            {
                string beforeManual = play.StateHash(out _); begin.onClick.Invoke(); yield return null; bool open1 = play.InTick; var pos = play.Read(selected); UserTurn("ManualMove", PlaySession.Move(selected, pos.X+1, pos.Y+1)); bool changedManual = play.Read(selected).X != pos.X;
                refreshDb.onClick.Invoke(); yield return null; bool monOk = play.InTick;
                save.onClick.Invoke(); yield return null; string saveMsg = status.text; bool saveRefused = play.InTick && saveMsg.Contains("틱");
                replay.onClick.Invoke(); yield return null; bool replayRefused = play.InTick && status.text.Contains("열린 틱");
                rollback.onClick.Invoke(); yield return null; Rec(tag + " Begin/Rollback", open1 && changedManual && !play.InTick && play.StateHash(out _) == beforeManual, $"열림 {open1}, 닫힘 {!play.InTick}");
                Rec(tag + " 열린 틱 중 Refresh/Save/Replay 거부·무중단", monOk && saveRefused && replayRefused, $"Refresh 유지 {monOk}, Save 거부 {saveRefused}({saveMsg}), Replay 거부 {replayRefused}");
            }
            if (strat != "None") { undo.onClick.Invoke(); yield return null; var branch = play.Read(selected); UserTurn("BranchMove", PlaySession.Move(selected,branch.X+3,branch.Y+2)); Rec(tag + " Branch", !play.CanRedo && play.Trace.Last().Committed, "Redo removed"); }
            else { batchMove.onClick.Invoke(); yield return null; Rec(tag+" H08", play.Trace.Last().Kind=="AtomicHot" && play.Trace.Last().Committed, status.text); damageStatus.onClick.Invoke(); yield return null; Rec(tag+" H10", play.Trace.Last().Kind=="AtomicHot",status.text); }
            if (toolsButton != null) { toolsButton.onClick.Invoke(); yield return null; dbRead.onClick.Invoke(); string page0=dbOutput.text; string beforeMonitor=play.StateHash(out _); autoMonitor.isOn=true; dbNext.onClick.Invoke(); yield return null; autoMonitor.isOn=false; Rec(tag+" Live DB page and monitor toggle", page0.Contains("Rows ") && dbOutput.text.Contains("offset 10") && beforeMonitor==play.StateHash(out _), Pick(dbModel)); closeTools.onClick.Invoke(); }
            replay.onClick.Invoke(); yield return null; Rec(tag + " Replay", lastReplay.StartsWith("일치"), lastReplay);
            string beforeSave = play.StateHash(out _); string oldSessionId = play.SessionId; (strat == "None" ? save : saveHistory).onClick.Invoke(); yield return null; (strat == "None" ? load : loadHistory).onClick.Invoke(); yield return null;
            Rec(tag + " Save/Load(" + lastSaveMode + ")", play != null && play.SessionId != oldSessionId && play.StateHash(out _) == beforeSave, "새 세션 해시 일치 " + (play != null && play.StateHash(out _) == beforeSave));
            replay.onClick.Invoke(); yield return null; Rec(tag + " Replay after Load", lastReplay.StartsWith("일치"), lastReplay);
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(outDir, $"screen-{++n}-{eng}-{strat}.png"));
            yield return new WaitForSeconds(0.5f);
        }
        // 지원하지 않는 조합은 실행 전에 설명한다.
        if (masterQuery != null) { toolsButton.onClick.Invoke(); SetDrop(masterEngine,"SQLiteNative"); SetDrop(masterCase,"A-02"); masterLoad.onClick.Invoke(); yield return null; Rec("Master Load",masterOutput.text.Contains("issues 0"),masterOutput.text); masterQuery.onClick.Invoke(); yield return null; Rec("Master Query",masterOutput.text.Contains("Pass"),masterOutput.text); closeTools.onClick.Invoke(); }
        SetDrop(engine, "LiteDB"); SetDrop(shape, "Document"); SetDrop(strategy, "SQLiteSnapshot"); open.onClick.Invoke(); yield return null;
        Rec("호환되지 않는 전략 거부", status != null && status.text.Contains("호환되지 않음"), status != null ? status.text : "");
        // 없는 입력 루트 → Missing 표시
        var saved = cliDataRoot; cliDataRoot = Path.Combine(Path.GetTempPath(), "sme8-no-data-" + Guid.NewGuid().ToString("N").Substring(0, 6)); data = null; Directory.CreateDirectory(cliDataRoot);
        SetDrop(engine, "SQLiteNative"); SetDrop(shape, "Relational"); SetDrop(strategy, "None"); open.onClick.Invoke(); yield return null;
        Rec("입력 없음 → Missing 표시", status != null && status.text.StartsWith("Missing"), status != null ? status.text : ""); cliDataRoot = saved; data = null;
        File.WriteAllText(Path.Combine(outDir, "ui-smoke.json"), new Newtonsoft.Json.Linq.JObject { ["Failures"] = fail, ["Steps"] = new Newtonsoft.Json.Linq.JArray(steps), ["Resolution"] = Screen.width + "x" + Screen.height, ["DataRoot"] = DataRoot }.ToString());
        Debug.Log($"[Phase8] UiSmoke 종료: 실패 {fail}/{steps.Count} → {outDir}");
        yield return new WaitForSeconds(0.5f);
        Application.Quit(fail == 0 ? 0 : 1);
    }

    void UserTurnProbe() { if (play != null && play.InTick) { var r = new HotResult(); play.Session.Execute(new HotCommand { Op = HotOp.H02, EntityId = selected, Amount = 1 }, null, r); } }

    // ---------------- 프레임 ----------------

    void Update()
    {
        frames++; float ms = Time.unscaledDeltaTime * 1000f; frameMsAvg = frameMsAvg * 0.95f + ms * 0.05f; if (ms > 16.67f) framesOverBudget++;
        if (benchRunning && progressText != null) progressText.text = benchProgress;
        if (!benchRunning && benchDone != null) { if (resultText != null) resultText.text = benchDone; Debug.Log("[Phase8] " + benchDone); benchDone = null; SetStatus("벤치마크 종료"); }
        if (quitRequested) { quitRequested = false; int c = selfFail > 0 ? 1 : exitCode; Debug.Log("[Phase8] Application.Quit(" + c + ")"); Application.Quit(c); return; }
        if(!benchRunning && Time.unscaledTime>=nextProcessSample) { nextProcessSample=Time.unscaledTime+1; ObserveProcessMemory(); }
        if (!benchRunning && perfText != null) perfText.text = $"FPS {(frameMsAvg > 0 ? 1000f / frameMsAvg : 0):F0}  FrameMs {frameMsAvg:F2}  16.67ms 초과 {framesOverBudget}/{frames}  GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}  힙 {GC.GetTotalMemory(false) / 1048576}MB  RSS {workingSetMb}MB / Private {privateMb}MB  관찰 {(autoMonitor != null && autoMonitor.isOn ? "On" : "Off")}";
        if (play == null || play.Disposed || benchRunning) return;
        var kb = Keyboard.current;
        if (kb != null && !(UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject?.GetComponent<InputField>() != null))
        {
            float dx = 0, dy = 0;
            if (kb.wKey.wasPressedThisFrame || kb.upArrowKey.wasPressedThisFrame) dy = 1; else if (kb.sKey.wasPressedThisFrame || kb.downArrowKey.wasPressedThisFrame) dy = -1;
            else if (kb.aKey.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame) dx = -1; else if (kb.dKey.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame) dx = 1;
            if (dx != 0 || dy != 0) { var cur = play.Read(selected); if (cur.Found && cur.HasPos) UserTurn("Move", PlaySession.Move(selected, cur.X + dx, cur.Y + dy)); }
            if (kb.spaceKey.wasPressedThisFrame) UserTurn("Attack", PlaySession.Damage(selected, 1));
        }
        if (toolsPanel != null && toolsPanel.activeSelf && autoMonitor != null && autoMonitor.isOn && Time.unscaledTime >= nextMonitor) { nextMonitor = Time.unscaledTime + 0.5f; ReadDb(); }
        if (playing && Time.unscaledTime >= nextAuto) { nextAuto = Time.unscaledTime + 0.25f; StepAuto(); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct ProcessMemoryCounters
    {
        public uint Size, PageFaultCount;
        public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPagedPool, QuotaPagedPool,
            QuotaPeakNonPagedPool, QuotaNonPagedPool, Pagefile, PeakPagefile, PrivateUsage;
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, uint size);
    void ObserveProcessMemory()
    {
        workingSetMb=privateMb=-1;
        if(Application.platform!=RuntimePlatform.WindowsEditor && Application.platform!=RuntimePlatform.WindowsPlayer)return;
        try
        {
            if(K32GetProcessMemoryInfo(new IntPtr(-1),out var counters,(uint)System.Runtime.InteropServices.Marshal.SizeOf<ProcessMemoryCounters>()))
            { workingSetMb=(long)(counters.WorkingSet.ToUInt64()/1048576); privateMb=(long)(counters.PrivateUsage.ToUInt64()/1048576); }
        }
        catch(Exception) { }
    }

    void SetStatus(string s) { if (status != null) status.text = s; Debug.Log("[Phase8] " + s); }

    void OnDestroy() { play?.Dispose(); runner?.Cancel(); }
}
