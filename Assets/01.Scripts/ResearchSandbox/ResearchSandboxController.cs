using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Manual research sandbox. All controls are serialized in ResearchSandbox.unity.</summary>
public sealed class ResearchSandboxController : MonoBehaviour
{
    // Scene references are deliberately explicit so the scene can be edited in Unity.
    [Header("Selection")]
    public Dropdown study, engine, shape, scale, complexity, distribution;
    public Button open, reset;
    public Text sessionLabel;
    [Header("Study A")]
    public GameObject queryPanel;
    public Dropdown queryCase;
    public InputField sql, repetitions;
    public Button preset, query, bulk;
    [Header("Studies B and C")]
    public GameObject runtimePanel, transactionPanel;
    public Dropdown operation;
    public InputField entity, key, amount, third, mode, failAfter, x, y, x2, y2;
    public Text argumentHint, entityLabel, transactionLabel;
    public Slider hp, mp;
    public Button sample, execute, inspect, mixed, begin, commit, rollback, hash;
    [Header("Results")]
    public Text result;
    public ScrollRect resultScroll;
    public Button clear;

    static readonly DataScale[] Scales = { DataScale.S100, DataScale.S1K };
    static readonly TargetFormat[] AFormats = {
        TargetFormat.SQLite_NativeC, TargetFormat.SQLite_ORM, TargetFormat.LiteDB, TargetFormat.RocksDB
    };
    static readonly string[] AEngines = { "SQLite Native", "SQLite ORM", "LiteDB", "RocksDB" };
    static readonly string[] RuntimeEngines = { "Collection", "Optimized Collection", "SQLite Native", "SQLite ORM", "LiteDB" };
    static readonly string[] OpHints = {
        "Entity ID", "Entity ID / Amount = damage", "Entity ID / X, Y = position", "Entity ID",
        "Entity ID", "Entity ID / Key = status instance", "Entity ID / Key = skill ID",
        "Sample batch of 16 entities (no manual inputs)", "Key = zone / X,Y = min / X2,Y2 = max", "Entity ID / Key = status instance / Amount = damage",
        "Entity ID / Key = min rarity / Amount = item type (0 any)",
        "Key = min rarity / Amount = max level / Third = item type (0 any)",
        "Entity ID / Key = item ID / Amount = quantity", "Entity ID / Key = inventory instance / Amount = quantity",
        "Entity ID / Key = slot / Amount = inventory instance / Mode 0 equip, 1 unequip",
        "Entity ID / Key = status ID / Amount = stacks / Third = ticks; Mode 1: Key = instance",
        "Entity ID = party ID", "Entity ID / Key = quest ID / Amount = progress / Mode / Fail after",
        "Key = definition / Amount = zone / X,Y,X2 = position; Mode 1: Entity ID = delete target",
        "No inputs"
    };

    HotPathSession session;
    CanonicalDataSet snapshot;
    string scratch, signature, baseline, lastHash, initialHash;
    long lastTick;

    bool IsA => study.value == 0;
    DataShape SelectedShape => (DataShape)shape.value;
    DataScale SelectedScale => Scales[scale.value];
    DataComplexity SelectedComplexity => (DataComplexity)complexity.value;
    DistributionProfile SelectedDistribution => (DistributionProfile)(distribution.value + 1);
    string Root => Application.streamingAssetsPath;
    string Signature => $"{study.value switch { 0 => "A", _ => "BC" }}/{engine.value}/{shape.value}/{scale.value}/{complexity.value}/{distribution.value}";

    void Awake()
    {
        scratch = Path.Combine(Application.temporaryCachePath, "ResearchSandbox-" + Guid.NewGuid().ToString("N"));
        study.onValueChanged.AddListener(_ => ChangeStudy());
        foreach (var selector in new[] { engine, shape, scale, complexity, distribution })
            selector.onValueChanged.AddListener(_ => SelectionChanged());
        operation.onValueChanged.AddListener(_ => UpdateHint());
        open.onClick.AddListener(() => Guard(Open));
        reset.onClick.AddListener(() => Guard(ResetSession));
        preset.onClick.AddListener(() => Guard(SetPreset));
        query.onClick.AddListener(() => Guard(RunQuery));
        bulk.onClick.AddListener(() => Guard(RunBulk));
        sample.onClick.AddListener(() => Guard(UseSample));
        execute.onClick.AddListener(() => Guard(RunOperation));
        inspect.onClick.AddListener(() => Guard(Inspect));
        mixed.onClick.AddListener(() => Guard(RunMixed));
        begin.onClick.AddListener(() => Guard(Begin));
        commit.onClick.AddListener(() => Guard(Commit));
        rollback.onClick.AddListener(() => Guard(Rollback));
        hash.onClick.AddListener(() => Guard(CheckHash));
        clear.onClick.AddListener(() => result.text = "");
        ChangeStudy();
    }

    void Guard(Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            Report("ERROR  " + e.Message);
            if (e is ForcedFailureException && session != null && session.InTick)
                Rollback();
        }
        finally { RefreshControls(); }
    }

    void ChangeStudy()
    {
        bool crossing = engine.options.Count != (IsA ? AEngines.Length : RuntimeEngines.Length);
        if (crossing)
        {
            CloseSession();
            engine.ClearOptions();
            engine.AddOptions((IsA ? AEngines : RuntimeEngines).ToList());
            engine.SetValueWithoutNotify(IsA ? 0 : 2);
        }
        queryPanel.SetActive(IsA);
        runtimePanel.SetActive(!IsA);
        transactionPanel.SetActive(study.value == 2);
        distribution.interactable = !IsA;
        if (IsA) SetPreset();
        UpdateHint();
        RefreshControls();
    }

    void SelectionChanged()
    {
        if (signature != null && signature != Signature)
        {
            CloseSession();
            Report("Selection changed. Open the selected dataset.");
        }
        if (IsA) SetPreset();
        RefreshControls();
    }

    void RefreshControls()
    {
        bool loaded = session != null;
        bool active = loaded && session.InTick;
        sessionLabel.text = IsA ? "V1  |  Read-only master data" :
            loaded ? $"{session.Engine} / {session.Shape}  |  Tick {lastTick}  |  {(active ? "OPEN TRANSACTION" : "READY")}" : "V2  |  No dataset open";
        open.interactable = !IsA && !active;
        reset.interactable = !IsA && !active && loaded;
        foreach (var selector in new[] { study, engine, shape, scale, complexity, distribution })
            selector.interactable = !active && (selector != distribution || !IsA);
        foreach (var button in new[] { sample, execute, inspect, mixed, begin, commit, rollback, hash })
            button.interactable = loaded;
        mixed.interactable = begin.interactable = hash.interactable = loaded && !active;
        commit.interactable = rollback.interactable = active;
        transactionLabel.text = active ? "Transaction OPEN  |  Changes are pending" :
            baseline == null ? "No active transaction" : "Last transaction baseline: " + Short(baseline);
    }

    void UpdateHint() => argumentHint.text = OpHints[operation.value];

    void Open()
    {
        if (IsA) return;
        if (session != null) CloseSession();
        var spec = new CanonicalDataSpec {
            RuntimeScale = SelectedScale, Complexity = SelectedComplexity, Distribution = SelectedDistribution, DataSeed = 42
        };
        bool collection = engine.value < 2;
        var format = engine.value == 4 ? V2StorageFormat.LiteDB : V2StorageFormat.SQLite;
        var actualShape = collection ? DataShape.Relational : SelectedShape;
        var directory = V2DatasetPath.ArtifactDirectory(Root, format, actualShape, SelectedScale.ToString(), CanonicalDataGenerator.ComputeDatasetId(spec));
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Published V2 dataset missing: " + directory);
        var artifact = V2DatasetBuilder.VerifyPublished(directory, format, actualShape);
        session = engine.value switch {
            0 => new CollectionSession(artifact.Restored),
            1 => new OptimizedCollectionSession(artifact.Restored),
            2 => new SqliteNativeSession(artifact.DbPath, actualShape),
            3 => new SqliteOrmSession(artifact.DbPath, actualShape),
            4 when actualShape == DataShape.Document => new LiteDbDocumentSession(artifact.DbPath),
            4 => new LiteDbFlatSession(artifact.DbPath, actualShape),
            _ => throw new InvalidOperationException("Unsupported engine")
        };
        signature = Signature;
        snapshot = artifact.Restored;
        initialHash = lastHash = artifact.RestoredHash;
        lastTick = snapshot.Runtime.World.CurrentTick;
        baseline = null;
        entity.text = snapshot.Runtime.Entities.First().EntityId.ToString();
        Report($"OPEN  {session.Engine} / {session.Shape} / {spec}\nEntities {snapshot.Runtime.Entities.Count:N0}  |  Hydration {session.HydrationMs:F3} ms  |  Prepare {session.PrepareMs:F3} ms\nCanonical SHA-256: {lastHash}");
        Inspect();
    }

    void ResetSession() { CloseSession(); Open(); }

    void CloseSession()
    {
        if (session != null)
        {
            try { if (session.InTick) session.RollbackTick(); }
            finally { session.Dispose(); session = null; }
        }
        signature = baseline = lastHash = initialHash = null;
        snapshot = null;
        lastTick = 0;
        entityLabel.text = "Open a V2 dataset to inspect live state.";
        hp.value = mp.value = 0;
    }

    void RequireSession()
    {
        if (session == null || signature != Signature) throw new InvalidOperationException("Open the selected dataset first.");
    }

    void SetPreset()
    {
        sql.text = ResearchSandboxQueryPresets.GetCaseQuery(SelectedShape, SelectedScale, SelectedComplexity, (char)('A' + queryCase.value));
        if (string.IsNullOrEmpty(sql.text)) Report("This preset is unavailable for the selected V1 dataset.");
    }

    BulkLoadContext V1Context() => new BulkLoadContext {
        StreamingAssetsRoot = Root, Shape = SelectedShape, Scale = SelectedScale, Complexity = SelectedComplexity
    };

    // V1 RocksDB can create lock/log files on open. Always use a private copy of the selected V1 artifact.
    BulkLoadContext CopyV1(out string copyRoot)
    {
        var context = V1Context();
        string folder = engine.value == 3 ? "RocksDB" : engine.value == 2 ? "LiteDB" : "SQLite";
        string original = engine.value == 3 ? context.GetDbFolderPath(folder) : context.GetDbFilePath(folder);
        copyRoot = Path.Combine(scratch, "v1-" + Guid.NewGuid().ToString("N"));
        context.StreamingAssetsRoot = copyRoot;
        string target = engine.value == 3 ? context.GetDbFolderPath(folder) : context.GetDbFilePath(folder);
        if (engine.value == 3)
        {
            if (!Directory.Exists(original)) throw new DirectoryNotFoundException(original);
            foreach (string file in Directory.GetFiles(original, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(target, file.Substring(original.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination);
            }
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(original, target);
        }
        return context;
    }

    void RunQuery()
    {
        var parsed = QuerySpecParser.Parse(sql.text);
        if (!parsed.IsSuccess) throw new InvalidOperationException(parsed.ErrorMessage);
        int count = Mathf.Clamp(ReadInt(repetitions), 1, 100);
        string copyRoot = null;
        try
        {
            var ctx = CopyV1(out copyRoot);
            using IQueryBenchmarkSession querySession = engine.value switch {
                0 => new SqliteNativeQueryEngine(ctx.GetDbFilePath("SQLite")),
                1 => new SqliteORMQueryEngine(ctx.GetDbFilePath("SQLite")),
                2 => new LiteDbQueryEngine(ctx.GetDbFilePath("LiteDB")),
                3 => new RocksDbQueryEngine(ctx.GetDbFolderPath("RocksDB")),
                _ => throw new InvalidOperationException("Unsupported engine")
            };
            var verification = querySession.ExecuteForVerification(parsed.Spec);
            if (!verification.IsSuccess) throw new InvalidOperationException(verification.ErrorMessage);
            var stats = BenchmarkRunner.MeasureQuerySession(querySession, parsed.Spec, 2, count);
            if (!stats.IsSuccess) throw new InvalidOperationException(stats.ErrorMessage);
            string sampleRows = string.Join("\n", verification.Rows.Take(5).Select(row => JsonConvert.SerializeObject(row)));
            Report($"QUERY  {querySession.FormatName}  |  {verification.Rows.Count:N0} rows  |  {stats.Iterations} iterations\nMedian {stats.MedianMs:F3} ms  |  P95 {stats.P95Ms:F3} ms  |  {(stats.AllocationMeasurementSupported ? stats.AllocBytesPerOp + " B/op" : "alloc unavailable")}  |  GC {stats.TotalGcCount}\n{sampleRows}");
        }
        finally { RemoveCopy(copyRoot); }
    }

    void RunBulk()
    {
        string copyRoot = null;
        try
        {
            var ctx = CopyV1(out copyRoot);
            if (!BulkLoadRegistry.TryGetModule(SelectedShape, out var module) ||
                !module.TryMeasure(AFormats[engine.value], ctx, out var measurement))
                throw new InvalidOperationException("The existing A bulk loader does not support this combination.");
            Report($"BULK LOAD  {measurement.FormatName}  |  {measurement.ExecutionTimeMs:F3} ms\nRetained {measurement.RetainedMemoryBytes:N0} B  |  Allocated {(measurement.AllocationMeasurementSupported ? measurement.TotalAllocatedBytes.ToString("N0") + " B" : "unavailable")}  |  GC {measurement.CollectionCount}");
        }
        finally { RemoveCopy(copyRoot); }
    }

    static void RemoveCopy(string path)
    {
        if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Directory.Delete(path, true);
    }

    void UseSample()
    {
        RequireSession();
        if (!session.InTick) Capture();
        if (operation.value < 10)
        {
            var op = (HotOp)(operation.value + 1);
            if (!HotOps.IsSupported(op, session.Complexity)) throw new InvalidOperationException("Requires " + HotOps.MinComplexity(op));
            var workload = HotWorkload.Create(snapshot, op, 0, 1, 16);
            var c = workload.Measure[0];
            Fill(c.EntityId, c.Key, c.Amount, 0, 0, 0, c.X, c.Y, c.X2, c.Y2);
        }
        else
        {
            var op = (ColdOp)(operation.value - 9);
            if (!ColdOps.IsSupported(op, session.Complexity)) throw new InvalidOperationException("Requires " + ColdOps.MinComplexity(op));
            var script = ColdScripts.Script(snapshot, op, ColdFixtureKeys.Pick(snapshot));
            var command = script.FirstOrDefault(c => c.IsCold && c.Cold.Op == op);
            if (!command.IsCold) throw new InvalidOperationException("No sample key in the current state.");
            var c = command.Cold;
            // The full scripted cases for consumption/equipment first grant an item.
            // For a single manual operation, select an instance already in this snapshot.
            if (op == ColdOp.C04 || op == ColdOp.C05)
            {
                var definitions = snapshot.Master.ItemDefinitions.ToDictionary(d => d.ItemId);
                var item = snapshot.Runtime.Inventory.FirstOrDefault(i =>
                    definitions[i.ItemId].ItemType == (op == ColdOp.C04 ? ItemType.Consumable : ItemType.Weapon));
                if (item != null)
                {
                    c.EntityId = item.OwnerId;
                    c.A = op == ColdOp.C04 ? item.InstanceId : (int)SlotType.MainHand;
                    c.B = op == ColdOp.C04 ? 1 : item.InstanceId;
                }
            }
            Fill(c.EntityId, c.A, c.B, c.C, c.Mode, c.FailAfter, c.X, c.Y, c.Z, 0);
        }
    }

    void Fill(int id, int k, int a, int t, int m, int fail, float px, float py, float px2, float py2)
    {
        entity.text = id.ToString(); key.text = k.ToString(); amount.text = a.ToString(); third.text = t.ToString();
        mode.text = m.ToString(); failAfter.text = fail.ToString();
        x.text = px.ToString(CultureInfo.InvariantCulture); y.text = py.ToString(CultureInfo.InvariantCulture);
        x2.text = px2.ToString(CultureInfo.InvariantCulture); y2.text = py2.ToString(CultureInfo.InvariantCulture);
    }

    void RunOperation()
    {
        RequireSession();
        var r = new HotResult();
        string name;
        double elapsed;
        if (operation.value < 10)
        {
            var op = (HotOp)(operation.value + 1);
            if (!HotOps.IsSupported(op, session.Complexity)) throw new InvalidOperationException("Requires " + HotOps.MinComplexity(op));
            HotWorkload workload = null;
            var cmd = new HotCommand { Op = op, EntityId = ReadInt(entity), Key = ReadInt(key), Amount = ReadInt(amount),
                X = ReadFloat(x), Y = ReadFloat(y), X2 = ReadFloat(x2), Y2 = ReadFloat(y2) };
            if (op == HotOp.H08)
            {
                if (session.InTick) throw new InvalidOperationException("H08 owns its transaction.");
                Capture();
                workload = HotWorkload.Create(snapshot, op, 0, 1, 16);
                cmd = workload.Measure[0];
            }
            var timer = Stopwatch.StartNew();
            session.Execute(cmd, workload, r);
            elapsed = timer.Elapsed.TotalMilliseconds;
            name = op.ToString();
        }
        else
        {
            var op = (ColdOp)(operation.value - 9);
            if (!ColdOps.IsSupported(op, session.Complexity)) throw new InvalidOperationException("Requires " + ColdOps.MinComplexity(op));
            var cmd = new ColdCommand { Op = op, EntityId = ReadInt(entity), A = ReadInt(key), B = ReadInt(amount),
                C = ReadInt(third), Mode = ReadInt(mode), FailAfter = ReadInt(failAfter), X = ReadFloat(x), Y = ReadFloat(y), Z = ReadFloat(x2) };
            var timer = Stopwatch.StartNew();
            session.ExecuteCold(cmd, r);
            elapsed = timer.Elapsed.TotalMilliseconds;
            name = op.ToString();
        }
        Report($"{name}  |  {elapsed:F3} ms  |  Status {r.Status}\nV0..V7: {r.V0}, {r.V1}, {r.V2}, {r.V3}, {r.V4}, {r.V5}, {r.V6}, {r.V7}\nItems ({r.Items.Count}): {string.Join(", ", r.Items.Take(24))}\nNames: {string.Join(", ", r.Names.Take(8))}");
        Inspect();
    }

    void RunMixed()
    {
        RequireSession();
        if (session.InTick) throw new InvalidOperationException("Finish the open transaction first.");
        Capture();
        var trace = MixedTraceGenerator.Generate(snapshot, new MixedProfile(), 1, (int)(lastTick % 100000));
        var r = new HotResult();
        var statuses = new Dictionary<int, int>();
        var timer = Stopwatch.StartNew();
        session.BeginTick();
        try
        {
            foreach (var c in trace.All)
            {
                TraceRunner.Run(session, c, r);
                statuses.TryGetValue(r.Status, out int count);
                statuses[r.Status] = count + 1;
            }
            session.CommitTick();
        }
        catch { session.RollbackTick(); throw; }
        double duration = timer.Elapsed.TotalMilliseconds;
        Capture();
        Report($"MIXED TICK  {trace.Commands} commands  |  {duration:F3} ms  |  Tick {lastTick}\nFrame budget 16.67 ms  |  Status counts: {string.Join(", ", statuses.Select(p => p.Key + "=" + p.Value))}\nTrace SHA-256: {trace.Hash}\nState SHA-256: {lastHash}");
        Inspect();
    }

    void Capture()
    {
        if (session.InTick) throw new InvalidOperationException("Finish the open transaction before exporting.");
        snapshot = session.ExportState(scratch);
        lastHash = CanonicalStateHash.Compute(snapshot);
        lastTick = snapshot.Runtime.World.CurrentTick;
    }

    void Begin()
    {
        RequireSession();
        Capture();
        baseline = lastHash;
        session.BeginTick();
        Report("BEGIN  |  Baseline SHA-256: " + baseline);
    }

    void Commit()
    {
        RequireSession();
        var timer = Stopwatch.StartNew();
        session.CommitTick();
        double elapsed = timer.Elapsed.TotalMilliseconds;
        Capture();
        Report($"COMMIT  |  {elapsed:F3} ms  |  Tick {lastTick}\nBefore: {baseline}\nAfter:  {lastHash}");
        Inspect();
    }

    void Rollback()
    {
        RequireSession();
        var timer = Stopwatch.StartNew();
        session.RollbackTick();
        double elapsed = timer.Elapsed.TotalMilliseconds;
        Capture();
        Report($"ROLLBACK  |  {elapsed:F3} ms  |  {(lastHash == baseline ? "PASS: exact Canonical state restored" : "FAIL: state differs")}\nBefore: {baseline}\nAfter:  {lastHash}");
        Inspect();
    }

    void CheckHash()
    {
        RequireSession();
        Capture();
        Report($"STATE  |  Tick {lastTick}  |  Entities {snapshot.Runtime.Entities.Count}\nInitial: {initialHash}\nCurrent: {lastHash}");
    }

    void Inspect()
    {
        RequireSession();
        int id = ReadInt(entity);
        var r = new HotResult();
        session.Execute(new HotCommand { Op = HotOp.H04, EntityId = id }, null, r);
        if (r.Status != HotCode.Ok)
        {
            entityLabel.text = $"Entity #{id}  |  Not found";
            hp.value = mp.value = 0;
            return;
        }
        string position = session.PeekPosition(id, out float px, out float py) ? $"({px:F2}, {py:F2})" : "N/A";
        hp.value = r.V2 == 0 ? 0 : (float)r.V1 / r.V2;
        mp.value = r.V4 == 0 ? 0 : (float)r.V3 / r.V4;
        entityLabel.text = $"Entity #{id}  |  Lv {r.V0}  |  {(r.V7 != 0 ? "Alive" : "Dead")}\nHP {r.V1}/{r.V2}  •  MP {r.V3}/{r.V4}\nATK {r.V5}  •  DEF {r.V6}  •  Position {position}";
    }

    static int ReadInt(InputField f) => int.Parse(f.text, CultureInfo.InvariantCulture);
    static float ReadFloat(InputField f) => float.Parse(f.text, CultureInfo.InvariantCulture);
    static string Short(string value) => value == null ? "-" : value.Substring(0, Math.Min(12, value.Length));

    void Report(string message)
    {
        result.text = message + "\n\n" + result.text;
        if (result.text.Length > 24000) result.text = result.text.Substring(0, 24000);
        resultScroll.verticalNormalizedPosition = 1;
        UnityEngine.Debug.Log("[Research Sandbox] " + message);
    }

    void OnDestroy()
    {
        CloseSession();
        RemoveCopy(scratch);
    }
}
