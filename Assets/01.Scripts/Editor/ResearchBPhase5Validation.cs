using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LiteDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 5 연구 B Cold-Path·Mixed-Path 검증·빠른 측정 배치.
/// 실행: Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchBPhase5Validation.RunPhase5
///   -sme5InputRoot &lt;V2 발행 루트(읽기 전용)&gt; -sme5ReportRoot &lt;보고 경로&gt;
///   [-sme5Scales S100] [-sme5Complexities C1_Low,C2_Mid,C3_High] [-sme5Mode Verify|Measure|Both] [-sme5Ops C01,..,C10,Mixed]
///   [-sme5Engines Collection,SQLiteNative/Relational,...] [-sme5Shapes Relational,Document,Sparse,Canonical]
///   [-sme5ColdWarmup 2] [-sme5ColdMeasure 8] [-sme5MixedWarmup 4] [-sme5MixedMeasure 12] [-sme5CommandsPerTick 100] [-sme5ActiveEntities 64] [-sme5Source "..."]
/// Verify는 모든 Complexity, Measure는 C3만 수행한다 (인계서 §7).
/// </summary>
public static class ResearchBPhase5Validation
{
    const int Seed = 42;
    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string runId, runDir, logPath;
    static ProfilerRecorder gcRecorder;
    static bool recorderAvailable;
    static long recorderNoisePer1000;
    static long Allocated() => recorderAvailable ? gcRecorder.CurrentValue : 0;

    static readonly (V2StorageFormat Format, DataShape Shape)[] Stores =
    {
        (V2StorageFormat.SQLite, DataShape.Relational), (V2StorageFormat.SQLite, DataShape.Document), (V2StorageFormat.SQLite, DataShape.Sparse),
        (V2StorageFormat.LiteDB, DataShape.Relational), (V2StorageFormat.LiteDB, DataShape.Document), (V2StorageFormat.LiteDB, DataShape.Sparse),
    };

    sealed class EngineSpec
    {
        public string Engine, Shape;
        public Func<HotPathSession> Create;
        public string Name => Engine + "/" + Shape;
    }

    sealed class Options
    {
        public string Mode; public List<string> Ops; public HashSet<string> Engines, Shapes;
        public int ColdWarmup, ColdMeasure, MixedWarmup, MixedMeasure;
        public MixedProfile Profile;
        public bool Verify => Mode == "Verify" || Mode == "Both";
        public bool Measure => Mode == "Measure" || Mode == "Both";
    }

    public static void RunPhase5()
    {
        passed = failed = 0; log.Clear(); logPath = null;
        int exitCode = 0;
        runId = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        try
        {
            var args = Args();
            string inputRoot = Full(Arg(args, "InputRoot", null) ?? throw new ArgumentException("-sme5InputRoot 필요"));
            string reportRoot = Full(Arg(args, "ReportRoot", null) ?? throw new ArgumentException("-sme5ReportRoot 필요"));
            var scales = Parse<DataScale>(Arg(args, "Scales", "S100"));
            var complexities = Parse<DataComplexity>(Arg(args, "Complexities", "C1_Low,C2_Mid,C3_High"));
            string mode = Arg(args, "Mode", "Both");
            if (mode != "Verify" && mode != "Measure" && mode != "Both" && mode != "Regression") throw new ArgumentException("-sme5Mode는 Verify|Measure|Both|Regression");
            var opt = new Options
            {
                Mode = mode,
                Ops = Arg(args, "Ops", string.Join(",", ColdOps.Standalone.Select(o => o.ToString()).Concat(new[] { "Mixed" }))).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList(),
                Engines = new HashSet<string>(Arg(args, "Engines", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase),
                Shapes = new HashSet<string>(Arg(args, "Shapes", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase),
                ColdWarmup = PositiveInt(Arg(args, "ColdWarmup", "2"), "ColdWarmup", true), ColdMeasure = PositiveInt(Arg(args, "ColdMeasure", "8"), "ColdMeasure"),
                MixedWarmup = PositiveInt(Arg(args, "MixedWarmup", "4"), "MixedWarmup", true), MixedMeasure = PositiveInt(Arg(args, "MixedMeasure", "12"), "MixedMeasure"),
                Profile = new MixedProfile { CommandsPerTick = PositiveInt(Arg(args, "CommandsPerTick", "100"), "CommandsPerTick"), Active = PositiveInt(Arg(args, "ActiveEntities", "64"), "ActiveEntities") },
            };
            foreach (var o in opt.Ops) if (o != "Mixed" && !Enum.TryParse<ColdOp>(o, out _)) throw new ArgumentException($"-sme5Ops '{o}' 해석 불가");
            string source = Arg(args, "Source", "-");

            if (!Directory.Exists(V2DatasetPath.V2Root(inputRoot))) throw new DirectoryNotFoundException("입력 V2 루트 없음: " + V2DatasetPath.V2Root(inputRoot));
            foreach (var forbidden in new[] { inputRoot, Full(Application.streamingAssetsPath), Full(Application.dataPath) })
                if (Overlaps(forbidden, reportRoot)) throw new ArgumentException($"보고 경로가 보호 경로와 겹침: {reportRoot} ↔ {forbidden}");

            runDir = Path.Combine(reportRoot, runId);
            Directory.CreateDirectory(runDir);
            logPath = Path.Combine(runDir, "phase5.log");
            string scratch = Path.Combine(runDir, "scratch");
            Log($"[Phase5] run {runId}, PID {Process.GetCurrentProcess().Id}, 소스 {source}");
            Log($"[Phase5] 입력 {inputRoot} (읽기 전용), 보고 {runDir}, Scale [{string.Join(",", scales)}], Complexity [{string.Join(",", complexities)}], Mode {mode}, Ops [{string.Join(",", opt.Ops)}]");
            Log($"[Phase5] Cold 워밍업 {opt.ColdWarmup}/측정 {opt.ColdMeasure}, Mixed 워밍업 {opt.MixedWarmup}틱/측정 {opt.MixedMeasure}틱, {opt.Profile.CommandsPerTick}명령/틱, 활성 {opt.Profile.Active}, PerTick, {HotPathSession.IndexProfile}");

            var environment = CaptureEnvironment(args, inputRoot, opt, source);
            var datasets = new JArray();
            foreach (var scale in scales)
                foreach (var complexity in complexities)
                    datasets.Add(RunDataset(inputRoot, scratch, scale, complexity, opt));

            var report = new JObject
            {
                ["RunId"] = runId, ["Environment"] = environment, ["Datasets"] = datasets, ["Passed"] = passed, ["Failed"] = failed,
                ["Note"] = "측정값은 Unity Editor 배치(Mono)의 빠른 프로파일이다. 프레임 예산 점유율(16.667ms)은 기한 초과 집계의 기준이며 합격 기준이 아니다. 소수 표본의 P95/P99는 극단값에 민감하다.",
            };
            File.WriteAllText(Path.Combine(runDir, "phase5-report.json"), report.ToString(Formatting.Indented), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(runDir, "phase5-report.md"), Markdown(report), new UTF8Encoding(false));
            if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
            Log($"[Phase5] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Log("[Phase5] 예상 밖 예외: " + ex);
            Debug.LogError(log.ToString());
            exitCode = 2;
        }
        if (gcRecorder.Valid) gcRecorder.Dispose();
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 데이터셋 ----------------

    static JObject RunDataset(string inputRoot, string scratch, DataScale scale, DataComplexity complexity, Options opt)
    {
        var spec = new CanonicalDataSpec { RuntimeScale = scale, Complexity = complexity, MasterProfile = MasterProfile.RuntimeDefaultV1, DataSeed = Seed, Distribution = DistributionProfile.FixedV1 };
        string datasetId = CanonicalDataGenerator.ComputeDatasetId(spec);
        string label = $"{scale}/{complexity}/FixedV1";
        Log($"[Phase5] ===== {label} ({datasetId})");
        var result = new JObject { ["Scale"] = scale.ToString(), ["Complexity"] = complexity.ToString(), ["Distribution"] = "FixedV1", ["DatasetId"] = datasetId, ["Seed"] = Seed, ["WorkloadSeed"] = HotWorkload.WorkloadSeed };

        var artifacts = new Dictionary<(V2StorageFormat, DataShape), V2Artifact>();
        var shaBefore = new Dictionary<string, string>();
        foreach (var (format, shape) in Stores)
        {
            var artifact = V2DatasetBuilder.VerifyPublished(V2DatasetPath.ArtifactDirectory(inputRoot, format, shape, scale.ToString(), datasetId), format, shape);
            artifacts[(format, shape)] = artifact;
            foreach (var f in new[] { artifact.DbPath, artifact.ManifestPath }) shaBefore[f] = Sha256(f);
            Check(artifact.RestoredHash == artifact.Manifest.CanonicalStateHash, $"{label} {format}/{shape}: VerifyPublished 통과");
        }
        var canonical = artifacts[(V2StorageFormat.SQLite, DataShape.Relational)].Restored;
        string initialHash = artifacts[(V2StorageFormat.SQLite, DataShape.Relational)].RestoredHash;
        Check(artifacts.Values.All(a => a.RestoredHash == initialHash), $"{label}: 여섯 저장 조합의 복원 해시 일치");
        result["InitialCanonicalHash"] = initialHash;

        var paths = artifacts.ToDictionary(kv => kv.Key, kv => kv.Value.DbPath);
        var engines = Engines(canonical, paths, opt);
        var keys = ColdFixtureKeys.Pick(canonical);
        result["Keys"] = JObject.FromObject(new { keys.Owner, keys.OtherOwner, keys.EmptyOwner, keys.QuestEntity, keys.QuestEntity2, keys.HeavyEntity, keys.Party, keys.StatusId, keys.StatusMax });
        if (opt.Mode == "Regression") result["Regression"] = VerifyRegression(label, datasetId, scratch, canonical, initialHash, engines, opt);
        if (opt.Verify) result["Verification"] = Verify(label, scratch, canonical, initialHash, engines, keys, opt);
        if (opt.Verify && complexity == DataComplexity.C3_High && opt.Ops.Contains("C08"))
            result["ContractFixture"] = VerifyContractFixture(label, datasetId, scratch, canonical, opt);
        if (opt.Measure)
        {
            if (complexity == DataComplexity.C3_High) result["Measurement"] = Measure(label, scratch, canonical, engines, keys, opt);
            else { Log($"[Phase5] {label}: 측정은 C3만 수행 — Skipped"); result["Measurement"] = new JObject { ["Status"] = "Skipped", ["Reason"] = "인계서: 짧은 측정은 S100/C3·S1K/C3" }; }
        }

        var changed = shaBefore.Where(kv => Sha256(kv.Key) != kv.Value).Select(kv => kv.Key).ToList();
        Check(changed.Count == 0, $"{label}: 원본 DB·Manifest {shaBefore.Count}개 SHA-256 전후 일치");
        result["SourcesPreserved"] = changed.Count == 0;
        return result;
    }

    static List<EngineSpec> Engines(CanonicalDataSet canonical, Dictionary<(V2StorageFormat, DataShape), string> paths, Options opt)
    {
        string Db(V2StorageFormat f, DataShape s) => paths[(f, s)];
        var all = new List<EngineSpec>
        {
            new EngineSpec { Engine = "Collection", Shape = "Canonical", Create = () => new CollectionSession(canonical) },
            new EngineSpec { Engine = "OptimizedCollection", Shape = "Canonical", Create = () => new OptimizedCollectionSession(canonical) },
        };
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse }) { var s = shape; all.Add(new EngineSpec { Engine = "SQLiteNative", Shape = s.ToString(), Create = () => new SqliteNativeSession(Db(V2StorageFormat.SQLite, s), s) }); }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse }) { var s = shape; all.Add(new EngineSpec { Engine = "SQLiteORM", Shape = s.ToString(), Create = () => new SqliteOrmSession(Db(V2StorageFormat.SQLite, s), s) }); }
        foreach (var shape in new[] { DataShape.Relational, DataShape.Document, DataShape.Sparse })
        {
            var s = shape;
            all.Add(new EngineSpec { Engine = "LiteDB", Shape = s.ToString(), Create = () => s == DataShape.Document ? (HotPathSession)new LiteDbDocumentSession(Db(V2StorageFormat.LiteDB, s)) : new LiteDbFlatSession(Db(V2StorageFormat.LiteDB, s), s) });
        }
        // 기준군(Collection)은 필터와 무관하게 항상 포함한다.
        return all.Where(e => e.Engine == "Collection" || ((opt.Engines.Count == 0 || opt.Engines.Contains(e.Engine) || opt.Engines.Contains(e.Name)) && (opt.Shapes.Count == 0 || opt.Shapes.Contains(e.Shape)))).ToList();
    }

    // ---------------- 재생 ----------------

    static void RequireRegression(bool ok, string problem)
    {
        if (!ok) throw new InvalidOperationException(problem);
    }

    static ColdCommand Command(ColdOp op, int entity = 0, int a = 0, int b = 0, int c = 0, int failAfter = 0) =>
        new ColdCommand { Op = op, EntityId = entity, A = a, B = b, C = c, FailAfter = failAfter };

    static JObject RegressionCase(string label, string test, EngineSpec engine, Action body)
    {
        string error = null;
        try { body(); } catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; }
        Check(error == null, $"{label} {test} {engine.Name}" + (error == null ? "" : " — " + error));
        return new JObject { ["Test"] = test, ["Engine"] = engine.Engine, ["Shape"] = engine.Shape, ["Status"] = error == null ? "Passed" : "Failed", ["Problem"] = error };
    }

    static JArray VerifyRegression(string label, string datasetId, string scratch, CanonicalDataSet canonical, string initialHash, List<EngineSpec> engines, Options opt)
    {
        var rows = new JArray();
        var keys = ColdFixtureKeys.Pick(canonical);
        if (canonical.Complexity == DataComplexity.C1_Low)
        {
            var script = ColdScripts.Script(canonical, ColdOp.C09, keys);
            RequireRegression(script.All(c => c.IsCold ? ColdOps.IsSupported(c.Cold.Op, canonical.Complexity) : HotOps.IsSupported(c.Hot.Op, canonical.Complexity)), "C1 C09 스크립트에 미지원 연산 존재");
            foreach (var e in engines) rows.Add(RegressionCase(label, "C1Unsupported", e, () =>
            {
                using (var s = e.Create())
                {
                    var r = new HotResult();
                    foreach (var op in ColdOps.Standalone.Where(o => !ColdOps.IsSupported(o, canonical.Complexity)))
                    {
                        s.ExecuteCold(Command(op, keys.Owner, keys.Consumable, 1), r);
                        RequireRegression(r.Status == ColdCode.Unsupported, $"{op}: Unsupported가 아님");
                    }
                    RequireRegression(HashOf(s, scratch, out _, out int issues) == initialHash && issues == 0, "미지원 명령이 상태를 변경함");
                }
            }));
            return rows;
        }
        if (canonical.Complexity != DataComplexity.C3_High) return rows;
        foreach (var row in VerifyContractFixture(label, datasetId, scratch, canonical, opt)) rows.Add(row);

        // 구조 변경 쓰기 두 번을 같은 초기 상태로 되풀이해 동일한 새 InstanceId, 초기/최종 해시 및 Native 준비 경계를 확인한다.
        var cmd = TraceCommand.FromCold(Command(ColdOp.C03, keys.Owner, keys.Consumable, 1));
        var step = new Step { Prep = Array.Empty<TraceCommand>(), Timed = cmd };
        var repeat = new List<Step> { step, step };
        var baseline = MeasureCold(engines.First(e => e.Engine == "Collection"), new List<Step>(), repeat, scratch, initialHash);
        foreach (var e in engines.Where(e => e.Engine == "Collection" || e.Engine == "OptimizedCollection" || e.Engine == "SQLiteNative" || (e.Engine == "SQLiteORM" && e.Shape == "Relational") || (e.Engine == "LiteDB" && e.Shape == "Document")))
        {
            var measured = e.Engine == "Collection" ? baseline : MeasureCold(e, new List<Step>(), repeat, scratch, initialHash);
            var row = RegressionCase(label, "ColdIndependentRepeat", e, () =>
            {
                RequireRegression(measured.Error == null, measured.Error);
                RequireRegression(CompareMeasured(baseline, measured) == null, CompareMeasured(baseline, measured));
                RequireRegression(measured.Results.Count == 2 && measured.Results.All(r => r[0] == ColdCode.Ok && r[1] == keys.NextInventory), "두 반복의 InstanceId 불일치");
                RequireRegression(measured.InitialHashes.Count == 2 && measured.InitialHashes.All(h => h == initialHash) && measured.SampleHashes.Count == 2 && measured.SampleHashes[0] == measured.SampleHashes[1], "반복 초기/최종 해시 불일치");
            });
            row["InitialHashes"] = new JArray(measured.InitialHashes); row["FinalHashes"] = new JArray(measured.SampleHashes);
            row["NativeStatementsPreparedDuringMeasure"] = measured.NativeStatementsPreparedDuringMeasure;
            rows.Add(row);
        }
        // Native Cold SQL의 Mixed 첫 틱 준비 역시 측정 경계 밖이어야 한다.
        var profile = new MixedProfile { Active = 64, CommandsPerTick = 100 };
        var trace = MixedTraceGenerator.Generate(canonical, profile, 1, 2);
        var empty = MixedTraceGenerator.Generate(canonical, profile, 0, 1);
        var mixedBase = MeasureMixed(engines.First(e => e.Engine == "Collection"), empty, trace, scratch, initialHash);
        foreach (var e in engines.Where(e => e.Engine == "Collection" || e.Engine == "SQLiteNative"))
        {
            var measured = e.Engine == "Collection" ? mixedBase : MeasureMixed(e, empty, trace, scratch, initialHash);
            var row = RegressionCase(label, "MixedNativePreparation", e, () =>
            {
                RequireRegression(measured.Error == null, measured.Error);
                RequireRegression(CompareMeasured(mixedBase, measured) == null, CompareMeasured(mixedBase, measured));
                RequireRegression(measured.Results.Count == 100, "Mixed trace 명령 수 불일치");
            });
            row["NativeStatementsPreparedDuringMeasure"] = measured.NativeStatementsPreparedDuringMeasure; row["FinalHash"] = measured.Hash;
            rows.Add(row);
        }
        return rows;
    }

    static JArray VerifyContractFixture(string label, string datasetId, string scratch, CanonicalDataSet canonical, Options opt)
    {
        // V2 발행물을 변경하지 않고 이름 해시 충돌·64비트 Tick·다중 보상을 동일 fixture에 구성한다.
        var m = canonical.Master;
        var rt = CanonicalClone.Runtime(canonical.Runtime);
        rt.World.CurrentTick = (long)int.MaxValue + 4; rt.World.CurrentTurn = 7;
        var quest = rt.Quests.OrderBy(q => q.EntityId).ThenBy(q => q.QuestId).First(q => q.State == QuestProgressState.InProgress);
        var firstReward = m.QuestRewards.First(r => r.QuestId == quest.QuestId);
        var extraItem = m.ItemDefinitions.First(i => i.ItemId != firstReward.ItemId && !m.QuestRewards.Any(r => r.QuestId == quest.QuestId && r.ItemId == i.ItemId));
        var pair = m.ItemDefinitions.OrderBy(i => i.ItemId).Where(i => i.ItemType == ItemType.Weapon).Take(2).ToArray();
        var input = new MasterDataInput();
        input.CharacterDefinitions.AddRange(m.CharacterDefinitions); input.ZoneDefinitions.AddRange(m.ZoneDefinitions);
        foreach (var item in m.ItemDefinitions)
        {
            // 두 문자열은 이전 FNV-1a 결과가 같은 것으로 알려진 충돌 fixture다.
            int at = Array.FindIndex(pair, i => i.ItemId == item.ItemId);
            input.ItemDefinitions.Add(at < 0 ? item : new ItemDefinition(item.ItemId, at == 0 ? "costarring" : "liquid", item.ItemType, ItemRarity.Legendary, 42, 1, item.BaseAttack, item.BaseDefense));
        }
        input.ItemTags.AddRange(m.ItemTags); input.StatusDefinitions.AddRange(m.StatusDefinitions); input.EffectDefinitions.AddRange(m.EffectDefinitions); input.ItemEffectLinks.AddRange(m.ItemEffectLinks);
        input.SkillDefinitions.AddRange(m.SkillDefinitions); input.SkillEffectLinks.AddRange(m.SkillEffectLinks); input.QuestDefinitions.AddRange(m.QuestDefinitions); input.QuestRewards.AddRange(m.QuestRewards);
        input.QuestRewards.Add(new QuestReward(quest.QuestId, extraItem.ItemId, 2)); input.LootTableEntries.AddRange(m.LootTableEntries);
        var fixture = new CanonicalDataSet(canonical.Complexity, new MasterData(input), rt);
        RequireRegression(CanonicalStateValidator.Validate(fixture).Count == 0, "회귀 fixture Canonical 불변 조건 위반");
        string initialHash = CanonicalStateHash.Compute(fixture);
        string dir = Path.Combine(scratch, "contract-fixture", datasetId); Directory.CreateDirectory(dir);
        var builders = new Dictionary<(V2StorageFormat, DataShape), IV2FormatBuilder>
        {
            [(V2StorageFormat.SQLite, DataShape.Relational)] = new SqliteV2FormatBuilder(), [(V2StorageFormat.SQLite, DataShape.Document)] = new SqliteDocumentV2FormatBuilder(), [(V2StorageFormat.SQLite, DataShape.Sparse)] = new SqliteSparseV2FormatBuilder(),
            [(V2StorageFormat.LiteDB, DataShape.Relational)] = new LiteDbRelationalV2FormatBuilder(), [(V2StorageFormat.LiteDB, DataShape.Document)] = new LiteDbV2FormatBuilder(), [(V2StorageFormat.LiteDB, DataShape.Sparse)] = new LiteDbSparseV2FormatBuilder(),
        };
        var paths = new Dictionary<(V2StorageFormat, DataShape), string>();
        foreach (var kv in builders)
        {
            var (format, shape) = kv.Key;
            string path = Path.Combine(dir, $"{format}_{shape}.db");
            var header = new V2ArtifactHeader { DatasetId = datasetId, CanonicalStateHash = initialHash, SchemaVersion = CanonicalDataSet.SchemaVersion, GeneratorVersion = CanonicalDataGenerator.GeneratorVersion, HashFormatVersion = CanonicalStateHash.FormatVersion, StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion, Complexity = fixture.Complexity.ToString(), Shape = shape.ToString(), Format = V2DatasetPath.FormatName(format) };
            kv.Value.Write(fixture, header, path, System.Threading.CancellationToken.None, null);
            RequireRegression(CanonicalStateHash.Compute(kv.Value.Read(path).Data) == initialHash, "fixture 재개방 해시 불일치"); paths[kv.Key] = path;
        }
        var rows = new JArray();
        foreach (var e in Engines(fixture, paths, opt)) rows.Add(RegressionCase(label, "ExactNameWorldAndMultiReward", e, () =>
        {
            using (var s = e.Create())
            {
                var r = new HotResult();
                var expected = fixture.Master.ItemDefinitions.Where(i => (int)i.Rarity >= (int)ItemRarity.Legendary && i.RequiredLevel <= 1 && i.ItemType == ItemType.Weapon).OrderBy(i => i.Price).ThenBy(i => i.ItemId).ToArray();
                s.ExecuteCold(Command(ColdOp.C02, a: (int)ItemRarity.Legendary, b: 1, c: (int)ItemType.Weapon), r);
                RequireRegression(r.Status == ColdCode.Ok && r.V0 == expected.Length && r.Names.SequenceEqual(expected.Select(i => i.Name)), "C02 원문 이름 불일치");
                RequireRegression(r.Items.SequenceEqual(expected.SelectMany(i => new[]{i.ItemId, (int)i.Rarity, i.RequiredLevel, i.Price})) && r.Names.Contains("costarring") && r.Names.Contains("liquid"), "C02 숫자 필드/정렬/충돌 fixture 불일치");
                s.ExecuteCold(Command(ColdOp.C10), r);
                long tick = ((long)r.V3 << 32) | (uint)r.V2;
                RequireRegression(r.Status == ColdCode.Ok && tick == rt.World.CurrentTick && r.V4 == rt.World.CurrentTurn, "C10 Int64 Tick 또는 Turn 불일치");
                RequireRegression(HashOf(s, scratch, out _, out int readIssues) == initialHash && readIssues == 0, "읽기 명령이 상태를 변경함");
                int required = fixture.Master.QuestDefinitions.First(q => q.QuestId == quest.QuestId).RequiredProgress;
                var rewards = fixture.Master.QuestRewards.Where(q => q.QuestId == quest.QuestId).OrderBy(q => q.ItemId).ToArray();
                RequireRegression(rewards.Length >= 2, "다중 보상 fixture 누락");
                s.ExecuteCold(Command(ColdOp.C08, quest.EntityId, quest.QuestId, required, failAfter: 1), r);
                RequireRegression(r.Status == ColdCode.RolledBack && HashOf(s, scratch, out _, out int rollbackIssues) == initialHash && rollbackIssues == 0, "보상 일부 지급 후 롤백 불일치");
                s.ExecuteCold(Command(ColdOp.C08, quest.EntityId, quest.QuestId, required), r);
                RequireRegression(r.Status == ColdCode.Ok && r.V2 == rewards.Length, "다중 보상 재시도 실패");
                string successHash = HashOf(s, scratch, out var rewarded, out int issues);
                var granted = rewarded.Runtime.Inventory.Where(i => i.InstanceId >= rt.World.NextInventoryInstanceId).OrderBy(i => i.InstanceId).ToArray();
                RequireRegression(issues == 0 && rewarded.Runtime.World.NextInventoryInstanceId == rt.World.NextInventoryInstanceId + rewards.Length && granted.Length == rewards.Length && granted.Select(i => (i.OwnerId, i.ItemId, i.Quantity)).SequenceEqual(rewards.Select(q => (quest.EntityId, q.ItemId, q.Quantity))) && rewarded.Runtime.Quests.Single(q => q.EntityId == quest.EntityId && q.QuestId == quest.QuestId).State == QuestProgressState.Rewarded, "지급 행/카운터/Quest 상태 불일치");
                s.ExecuteCold(Command(ColdOp.C08, quest.EntityId, quest.QuestId, required), r);
                RequireRegression(r.Status == ColdCode.AlreadyRewarded && HashOf(s, scratch, out _, out _) == successHash, "중복 보상 무변경 실패");
            }
        }));
        return rows;
    }

    sealed class Run
    {
        public List<int[]> Results = new List<int[]>();
        public string Hash, Error;
        public int Issues = -1;
        public double HydrationMs, PrepareMs, ExportMs;
        public bool AtomicOk = true;
        public string AtomicDetail;
        public CanonicalDataSet State;
    }

    static int[] Snapshot(HotResult r)
    {
        var tmp = new List<int>(HotResult.ScalarCount + 1 + r.Items.Count);
        r.AppendTo(tmp);
        return tmp.ToArray();
    }

    static string HashOf(HotPathSession s, string scratch, out CanonicalDataSet state, out int issues)
    {
        state = s.ExportState(scratch);
        issues = CanonicalStateValidator.Validate(state).Count;
        return CanonicalStateHash.Compute(state);
    }

    /// <summary>명령 목록을 새 세션에서 재생한다. FailAfter가 있는 C08은 명령 전후 해시로 롤백(무변경)을 직접 확인한다.</summary>
    static Run RunScript(EngineSpec e, List<TraceCommand> script, string scratch)
    {
        var run = new Run();
        try
        {
            using (var s = e.Create())
            {
                run.HydrationMs = s.HydrationMs; run.PrepareMs = s.PrepareMs;
                var r = new HotResult();
                foreach (var c in script)
                {
                    string before = c.IsCold && c.Cold.FailAfter > 0 ? HashOf(s, scratch, out _, out _) : null;
                    TraceRunner.Run(s, c, r);
                    run.Results.Add(Snapshot(r));
                    if (before != null)
                    {
                        string after = HashOf(s, scratch, out _, out _);
                        bool ok = r.Status == ColdCode.RolledBack && after == before;
                        if (!ok) { run.AtomicOk = false; run.AtomicDetail = $"강제 실패 뒤 상태 {(after == before ? "동일" : "다름")}, Status {r.Status}"; }
                    }
                }
                var sw = Stopwatch.StartNew();
                run.Hash = HashOf(s, scratch, out run.State, out run.Issues);
                run.ExportMs = sw.Elapsed.TotalMilliseconds;
            }
        }
        catch (Exception ex) { run.Error = ex.GetType().Name + ": " + ex.Message; }
        return run;
    }

    static string Compare(List<TraceCommand> script, Run expected, Run actual)
    {
        if (actual.Error != null) return "예외 — " + actual.Error;
        if (expected.Results.Count != actual.Results.Count) return $"결과 수 {actual.Results.Count} ≠ {expected.Results.Count}";
        for (int i = 0; i < expected.Results.Count; i++)
            if (!expected.Results[i].SequenceEqual(actual.Results[i]))
                return $"명령 #{i} {script[i].Name} 결과 [{string.Join(",", actual.Results[i].Take(12))}] ≠ 기준 [{string.Join(",", expected.Results[i].Take(12))}]";
        if (actual.Hash != expected.Hash) return $"최종 해시 {Short(actual.Hash)} ≠ 기준 {Short(expected.Hash)}";
        if (actual.Issues != 0) return $"검증기 이슈 {actual.Issues}건";
        return null;
    }

    // ---------------- 정합성 ----------------

    static readonly Dictionary<ColdOp, string[]> Required = new Dictionary<ColdOp, string[]>
    {
        [ColdOp.C01] = new[] { "Ok", "NotFound" }, [ColdOp.C02] = new[] { "Ok" }, [ColdOp.C03] = new[] { "Ok", "NotFound", "Rejected" },
        [ColdOp.C04] = new[] { "Ok", "NotFound", "Rejected" }, [ColdOp.C05] = new[] { "Ok", "NotFound", "Rejected" }, [ColdOp.C06] = new[] { "Ok", "NotFound", "Rejected" },
        [ColdOp.C07] = new[] { "Ok" }, [ColdOp.C08] = new[] { "Ok", "NotFound", "Rejected", "AlreadyRewarded", "RolledBack" }, [ColdOp.C09] = new[] { "Ok", "NotFound", "Rejected" },
        [ColdOp.C10] = new[] { "Ok" },
    };

    static string StatusName(int s) => s == ColdCode.Ok ? "Ok" : s == ColdCode.NotFound ? "NotFound" : s == ColdCode.Rejected ? "Rejected" : s == ColdCode.AlreadyRewarded ? "AlreadyRewarded" : s == ColdCode.RolledBack ? "RolledBack" : s == ColdCode.Unsupported ? "Unsupported" : "Status" + s;

    static JObject Verify(string label, string scratch, CanonicalDataSet canonical, string initialHash, List<EngineSpec> engines, ColdFixtureKeys keys, Options opt)
    {
        var rows = new JArray();
        // 초기 적재 상태가 원본과 같은지 (엔진별 1회).
        foreach (var e in engines)
        {
            try
            {
                using (var s = e.Create())
                {
                    string h = HashOf(s, scratch, out _, out int issues);
                    Check(h == initialHash && issues == 0, $"{label} {e.Name}: 초기 적재 해시 일치·검증기 이슈 0 (적재 {s.HydrationMs:F1}ms, 준비 {s.PrepareMs:F1}ms)");
                }
            }
            catch (Exception ex) { Check(false, $"{label} {e.Name}: 초기 적재 실패 — {ex.Message}"); }
        }

        foreach (var opName in opt.Ops.Where(o => o != "Mixed"))
        {
            var op = (ColdOp)Enum.Parse(typeof(ColdOp), opName);
            if (!ColdOps.IsSupported(op, canonical.Complexity))
            {
                Log($"[Phase5] {label} {op}: {canonical.Complexity}에서 Unsupported");
                foreach (var e in engines) rows.Add(new JObject { ["Op"] = op.ToString(), ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = "Unsupported" });
                continue;
            }
            var script = ColdScripts.Script(canonical, op, keys);
            if (script.Count == 0) { Log($"[Phase5] {label} {op}: 데이터에 필요한 키 없음 — Skipped"); foreach (var e in engines) rows.Add(new JObject { ["Op"] = op.ToString(), ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = "Skipped", ["Reason"] = "필요한 키 없음" }); continue; }
            var baselineSpec = engines.First(e => e.Engine == "Collection");
            var baseline = RunScript(baselineSpec, script, scratch);
            Check(baseline.Error == null && baseline.Issues == 0 && baseline.AtomicOk, $"{label} {op} 기준(Collection): 실행·검증기 0·원자성 {baseline.Error ?? baseline.AtomicDetail ?? ""}");
            var seen = new HashSet<string>();
            for (int i = 0; i < script.Count; i++)
                if (script[i].IsCold && script[i].Cold.Op == op && baseline.Results.Count > i) seen.Add(StatusName(baseline.Results[i][0]));
            var missing = Required[op].Where(r => !seen.Contains(r) && !(op == ColdOp.C08 && keys.QuestId2 == 0 && r == "RolledBack")).ToList();
            Check(missing.Count == 0, $"{label} {op}: 경계 범주 관측 [{string.Join(",", seen.OrderBy(x => x))}]" + (missing.Count > 0 ? $" — 누락 [{string.Join(",", missing)}]" : ""));
            foreach (var e in engines)
            {
                var run = e.Engine == "Collection" ? baseline : RunScript(e, script, scratch);
                string problem = Compare(script, baseline, run);
                if (problem == null && !run.AtomicOk) problem = "원자성: " + run.AtomicDetail;
                Check(problem == null, $"{label} {op} {e.Name}: 결과·최종 해시 기준 일치·롤백 확인" + (problem != null ? " — " + problem : ""));
                rows.Add(new JObject
                {
                    ["Op"] = op.ToString(), ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = problem == null ? "Passed" : "Failed", ["Problem"] = problem,
                    ["Commands"] = script.Count, ["FinalHash"] = run.Hash, ["ValidatorIssues"] = run.Issues, ["HydrationMs"] = run.HydrationMs, ["PrepareMs"] = run.PrepareMs,
                });
            }
        }

        var mixed = new JArray();
        if (opt.Ops.Contains("Mixed")) foreach (var row in VerifyMixed(label, scratch, canonical, engines, opt)) mixed.Add(row);
        return new JObject { ["ColdOperations"] = rows, ["Mixed"] = mixed };
    }

    sealed class MixedRun
    {
        public List<int[]> Results = new List<int[]>();
        public string HashAfterTick0, HashAfterRollback, FinalHash, Error;
        public int Issues = -1; public long FinalTick = -1; public int Counters;
    }

    /// <summary>정상 틱 → 강제 실패 틱(절반 실행 뒤 롤백) → 같은 틱 재시도 → 후속 틱. 실패 틱은 상태·카운터·Tick을 복구해야 한다.</summary>
    static MixedRun RunMixed(EngineSpec e, MixedTrace trace, string scratch)
    {
        var run = new MixedRun();
        try
        {
            using (var s = e.Create())
            {
                var r = new HotResult();
                void Tick(int t, int stopAfter, List<int[]> sink)
                {
                    s.BeginTick();
                    try
                    {
                        var cmds = trace.Ticks[t];
                        for (int i = 0; i < cmds.Length; i++)
                        {
                            if (i == stopAfter) throw new ForcedFailureException("Mixed 강제 실패 틱");
                            TraceRunner.Run(s, cmds[i], r);
                            sink?.Add(Snapshot(r));
                        }
                        s.CommitTick();
                    }
                    catch { s.RollbackTick(); throw; }
                }
                Tick(0, -1, run.Results);
                run.HashAfterTick0 = HashOf(s, scratch, out _, out _);
                try { Tick(1, trace.Ticks[1].Length / 2, null); } catch (ForcedFailureException) { }
                run.HashAfterRollback = HashOf(s, scratch, out _, out _);
                for (int t = 1; t < trace.Ticks.Length; t++) Tick(t, -1, run.Results);
                run.FinalHash = HashOf(s, scratch, out var state, out run.Issues);
                run.FinalTick = state.Runtime.World.CurrentTick;
                run.Counters = state.Runtime.World.NextInventoryInstanceId;
            }
        }
        catch (Exception ex) { run.Error = ex.GetType().Name + ": " + ex.Message; }
        return run;
    }

    static IEnumerable<JObject> VerifyMixed(string label, string scratch, CanonicalDataSet canonical, List<EngineSpec> engines, Options opt)
    {
        var trace = MixedTraceGenerator.Generate(canonical, opt.Profile, 3, 0);
        string again = MixedTraceGenerator.Generate(canonical, opt.Profile, 3, 0).Hash;
        Check(trace.Hash == again, $"{label} Mixed: 같은 시드·데이터에서 Trace 재생성 해시 동일 ({trace.Hash.Substring(0, 12)}…, {trace.Commands}명령/3틱)");
        var counts = trace.All.GroupBy(c => c.Name).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        Log($"[Phase5] {label} Mixed 구성: " + string.Join(", ", counts.Select(kv => $"{kv.Key}={kv.Value}")));
        var baseline = RunMixed(engines.First(e => e.Engine == "Collection"), trace, scratch);
        Check(baseline.Error == null, $"{label} Mixed 기준: 실행 {baseline.Error ?? ""}");
        var statusCounts = baseline.Results.GroupBy(r => r[0]).ToDictionary(g => g.Key, g => g.Count());
        foreach (var e in engines)
        {
            var run = e.Engine == "Collection" ? baseline : RunMixed(e, trace, scratch);
            string problem = null;
            if (run.Error != null) problem = "예외 — " + run.Error;
            else if (run.HashAfterRollback != run.HashAfterTick0) problem = "실패 틱 롤백 뒤 상태가 틱 이전과 다름";
            else if (run.FinalTick != trace.Ticks.Length) problem = $"CurrentTick {run.FinalTick} ≠ {trace.Ticks.Length} (성공 틱마다 1 증가해야 함)";
            else if (run.Results.Count != baseline.Results.Count) problem = $"결과 수 {run.Results.Count} ≠ {baseline.Results.Count}";
            else
            {
                for (int i = 0; i < run.Results.Count && problem == null; i++)
                    if (!run.Results[i].SequenceEqual(baseline.Results[i])) problem = $"결과 #{i} [{string.Join(",", run.Results[i].Take(12))}] ≠ 기준 [{string.Join(",", baseline.Results[i].Take(12))}]";
                if (problem == null && run.FinalHash != baseline.FinalHash) problem = $"최종 해시 {Short(run.FinalHash)} ≠ 기준 {Short(baseline.FinalHash)}";
                if (problem == null && run.HashAfterTick0 != baseline.HashAfterTick0) problem = "틱 0 직후 상태 해시가 기준과 다름";
                if (problem == null && run.Issues != 0) problem = $"검증기 이슈 {run.Issues}건";
            }
            Check(problem == null, $"{label} Mixed {e.Name}: 정상틱·강제실패틱 롤백·재시도·최종 해시 기준 일치" + (problem != null ? " — " + problem : ""));
            yield return new JObject
            {
                ["Op"] = "Mixed", ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = problem == null ? "Passed" : "Failed", ["Problem"] = problem,
                ["TraceHash"] = trace.Hash, ["Ticks"] = trace.Ticks.Length, ["Commands"] = trace.Commands, ["FinalTick"] = run.FinalTick, ["FinalHash"] = run.FinalHash,
                ["RollbackRestoredState"] = run.HashAfterRollback == run.HashAfterTick0,
            };
        }
    }

    // ---------------- 측정 ----------------

    sealed class Step { public TraceCommand[] Prep; public TraceCommand Timed; }

    /// <summary>연산별 측정 단계. 각 단계는 동일 초기 상태에서 독립적으로 실행한다.</summary>
    static List<Step> MeasureSteps(CanonicalDataSet d, ColdFixtureKeys k, string op, int n, int offset)
    {
        var rt = d.Runtime;
        var active = rt.Entities.Select(e => e.EntityId).OrderBy(x => x).Take(64).ToArray();
        var withInventory = rt.Inventory.Select(i => i.OwnerId).Distinct().OrderBy(x => x).ToArray();
        if (withInventory.Length == 0) withInventory = active;
        var quests = rt.Quests.Where(q => q.State == QuestProgressState.InProgress).OrderBy(q => q.EntityId).ThenBy(q => q.QuestId).ToArray();
        var qreq = d.Master.QuestDefinitions.ToDictionary(x => x.QuestId, x => x.RequiredProgress);
        TraceCommand Cm(ColdOp o, int entity = 0, int a = 0, int b = 0, int c = 0, int mode = 0, float x = 0, float y = 0, float z = 0) =>
            TraceCommand.FromCold(new ColdCommand { Op = o, EntityId = entity, A = a, B = b, C = c, Mode = mode, X = x, Y = y, Z = z });
        var steps = new List<Step>();
        for (int i = 0; i < n; i++)
        {
            int idx = i + offset;
            int ni = k.NextInventory, ne = k.NextEntity;
            var none = new TraceCommand[0];
            switch (op)
            {
                case "C01": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C01, withInventory[idx % withInventory.Length], 1 + idx % 3, 0) }); break;
                case "C02": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C02, 0, 3, 40 + idx, 0) }); break;
                case "C03": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C03, active[idx % active.Length], k.Consumable, 1 + idx % 3) }); break;
                case "C04": { var p = Cm(ColdOp.C03, active[idx % active.Length], k.Consumable, 2); steps.Add(new Step { Prep = new[] { p }, Timed = Cm(ColdOp.C04, active[idx % active.Length], ni, 1) }); break; }
                case "C05": { var p = Cm(ColdOp.C03, active[idx % active.Length], k.Weapon, 1); steps.Add(new Step { Prep = new[] { p }, Timed = Cm(ColdOp.C05, active[idx % active.Length], (int)SlotType.MainHand, ni) }); break; }
                case "C06": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C06, active[idx % active.Length], k.StatusId, 1, 3) }); break;
                case "C07": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C07, k.Party) }); break;
                case "C08": { var q = quests[idx % quests.Length]; steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C08, q.EntityId, q.QuestId, qreq[q.QuestId]) }); break; }
                case "C09c": steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C09, 0, k.DefinitionId, k.ZoneId, 0, 0, 1f + idx, 2f, 3f) }); break;
                case "C09d": { var p = Cm(ColdOp.C09, 0, k.DefinitionId, k.ZoneId, 0, 0, 1f + idx, 2f, 3f); steps.Add(new Step { Prep = new[] { p }, Timed = Cm(ColdOp.C09, ne, 0, 0, 0, 1) }); break; }
                default: steps.Add(new Step { Prep = none, Timed = Cm(ColdOp.C10) }); break;
            }
        }
        return steps;
    }

    sealed class Stat
    {
        public double Avg, Median, P95, P99, Max, Min;
        public static Stat Of(List<double> ms)
        {
            var s = ms.OrderBy(x => x).ToList();
            double Pct(double p) => s[Math.Max(0, Math.Min(s.Count - 1, (int)Math.Ceiling(p * s.Count) - 1))];
            return new Stat { Avg = s.Average(), Median = Pct(0.5), P95 = Pct(0.95), P99 = Pct(0.99), Max = s[s.Count - 1], Min = s[0] };
        }
        public JObject ToJson() => new JObject { ["AverageMs"] = Avg, ["MedianMs"] = Median, ["P95Ms"] = P95, ["P99Ms"] = P99, ["MaxMs"] = Max, ["MinMs"] = Min };
    }

    sealed class MeasuredRun
    {
        public List<double> Ms = new List<double>(); public long Bytes; public bool BytesValid = true;
        public int GC0, GC1, GC2; public List<int[]> Results = new List<int[]>();
        public string Hash, Error; public int Issues = -1; public double HydrationMs, PrepareMs;
        public readonly List<string> InitialHashes = new List<string>(), SampleHashes = new List<string>();
        public int NativeStatementsPreparedDuringMeasure;
        public long WsAfterLoad = -1, PrivAfterLoad = -1; public double[] TickAlloc;
    }

    static JObject Measure(string label, string scratch, CanonicalDataSet canonical, List<EngineSpec> engines, ColdFixtureKeys keys, Options opt)
    {
        var result = new JObject();
        var cold = new JArray();
        var coldOps = opt.Ops.Where(o => o != "Mixed").SelectMany(o => o == "C09" ? new[] { "C09c", "C09d" } : new[] { o }).ToList();
        foreach (var op in coldOps)
        {
            var baseOp = (ColdOp)Enum.Parse(typeof(ColdOp), op.Substring(0, 3));
            if (!ColdOps.IsSupported(baseOp, canonical.Complexity)) { foreach (var e in engines) cold.Add(Row(op, e, "Unsupported")); continue; }
            var warm = MeasureSteps(canonical, keys, op, opt.ColdWarmup, 1000);
            var meas = MeasureSteps(canonical, keys, op, opt.ColdMeasure, 0);
            if (meas.Any(s => s.Timed.IsCold && s.Timed.Cold.Op == ColdOp.C08) && !canonical.Runtime.Quests.Any(q => q.State == QuestProgressState.InProgress)) { foreach (var e in engines) cold.Add(Row(op, e, "Skipped", "InProgress 퀘스트 없음")); continue; }
            MeasuredRun baseline = null;
            foreach (var e in engines)
            {
                var run = MeasureCold(e, warm, meas, scratch, CanonicalStateHash.Compute(canonical));
                if (e.Engine == "Collection") baseline = run;
                string problem = run.Error != null ? "예외 — " + run.Error : CompareMeasured(baseline, run);
                Check(problem == null, $"{label} {op} {e.Name}: 측정 결과·최종 해시 기준 일치 — " + (run.Ms.Count > 0 ? $"avg {run.Ms.Average():F4}ms, p99 {Stat.Of(run.Ms).P99:F4}ms, {BytesPerOp(run, run.Ms.Count)} B/op" : "측정 없음") + (problem != null ? " — " + problem : ""));
                var row = Row(op, e, problem == null ? "Passed" : "Failed", problem);
                if (problem == null)
                {
                    row["Iterations"] = run.Ms.Count; row["Warmup"] = opt.ColdWarmup; row["Stats"] = Stat.Of(run.Ms).ToJson();
                    row["OpsPerSecond"] = 1000.0 / run.Ms.Average(); row["ManagedBytesPerOp"] = run.BytesValid ? (JToken)BytesPerOp(run, run.Ms.Count) : "Unavailable";
                    row["GC"] = $"{run.GC0}/{run.GC1}/{run.GC2}"; row["HydrationMs"] = run.HydrationMs; row["PrepareMs"] = run.PrepareMs;
                    row["WorkingSetAfterLoad"] = run.WsAfterLoad; row["PrivateBytesAfterLoad"] = run.PrivAfterLoad; row["FinalHash"] = run.Hash;
                    row["InitialHashes"] = new JArray(run.InitialHashes); row["SampleHashes"] = new JArray(run.SampleHashes);
                    row["NativeStatementsPreparedDuringMeasure"] = run.NativeStatementsPreparedDuringMeasure;
                    row["Outcomes"] = JObject.FromObject(run.Results.GroupBy(r => StatusName(r[0])).ToDictionary(g => g.Key, g => g.Count()));
                }
                cold.Add(row);
            }
        }
        result["Cold"] = cold;

        var mixed = new JArray();
        if (opt.Ops.Contains("Mixed"))
        {
            var warmTrace = MixedTraceGenerator.Generate(canonical, opt.Profile, opt.MixedWarmup, 1);
            var measTrace = MixedTraceGenerator.Generate(canonical, opt.Profile, opt.MixedMeasure, 2);
            Log($"[Phase5] {label} Mixed 측정 Trace: 워밍업 {warmTrace.Hash.Substring(0, 12)}…, 측정 {measTrace.Hash.Substring(0, 12)}… ({measTrace.Commands}명령/{measTrace.Ticks.Length}틱)");
            var comp = measTrace.All.GroupBy(c => c.Name).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
            result["MixedComposition"] = JObject.FromObject(comp);
            MeasuredRun baseline = null;
            foreach (var e in engines)
            {
                var run = MeasureMixed(e, warmTrace, measTrace, scratch, CanonicalStateHash.Compute(canonical));
                if (e.Engine == "Collection") baseline = run;
                string problem = run.Error != null ? "예외 — " + run.Error : CompareMeasured(baseline, run);
                var st = run.Ms.Count > 0 ? Stat.Of(run.Ms) : null;
                Check(problem == null, $"{label} Mixed {e.Name}: 측정 틱 결과·최종 해시 기준 일치" + (st != null ? $" — tick avg {st.Avg:F3}ms, p99 {st.P99:F3}ms, 예산 초과 {run.Ms.Count(m => m > MixedProfile.FrameBudgetMs)}/{run.Ms.Count}" : "") + (problem != null ? " — " + problem : ""));
                var row = Row("Mixed", e, problem == null ? "Passed" : "Failed", problem);
                row["TraceHash"] = measTrace.Hash; row["WarmupTraceHash"] = warmTrace.Hash;
                if (problem == null)
                {
                    int misses = run.Ms.Count(m => m > MixedProfile.FrameBudgetMs);
                    row["Ticks"] = run.Ms.Count; row["WarmupTicks"] = opt.MixedWarmup; row["CommandsPerTick"] = opt.Profile.CommandsPerTick; row["ActiveEntities"] = opt.Profile.Active;
                    row["TickStats"] = st.ToJson(); row["TicksPerSecond"] = 1000.0 / st.Avg;
                    row["FrameBudgetShareAvg"] = st.Avg / MixedProfile.FrameBudgetMs; row["FrameBudgetShareP99"] = st.P99 / MixedProfile.FrameBudgetMs;
                    row["DeadlineMissCount"] = misses; row["DeadlineMissRate"] = (double)misses / run.Ms.Count;
                    row["ManagedBytesPerTick"] = run.BytesValid ? (JToken)BytesPerOp(run, run.Ms.Count) : "Unavailable";
                    row["GC"] = $"{run.GC0}/{run.GC1}/{run.GC2}"; row["HydrationMs"] = run.HydrationMs; row["PrepareMs"] = run.PrepareMs;
                    row["WorkingSetAfterLoad"] = run.WsAfterLoad; row["PrivateBytesAfterLoad"] = run.PrivAfterLoad; row["FinalHash"] = run.Hash;
                    row["EditorMainThreadFrameShare"] = "Unavailable";
                }
                mixed.Add(row);
            }
        }
        result["Mixed"] = mixed;
        return result;
    }

    static JObject Row(string op, EngineSpec e, string status, string problem = null) =>
        new JObject { ["Op"] = op, ["Engine"] = e.Engine, ["Shape"] = e.Shape, ["Status"] = status, ["Problem"] = problem };

    static JToken BytesPerOp(MeasuredRun r, int n) => r.Bytes < 0 ? -1 : (double)r.Bytes / Math.Max(1, n);

    static string CompareMeasured(MeasuredRun baseline, MeasuredRun run)
    {
        if (baseline == null || baseline.Error != null) return "기준 실행 없음";
        if (run.Results.Count != baseline.Results.Count) return $"결과 수 {run.Results.Count} ≠ {baseline.Results.Count}";
        for (int i = 0; i < run.Results.Count; i++)
            if (!run.Results[i].SequenceEqual(baseline.Results[i])) return $"결과 #{i} [{string.Join(",", run.Results[i].Take(12))}] ≠ 기준 [{string.Join(",", baseline.Results[i].Take(12))}]";
        if (run.Hash != baseline.Hash) return $"최종 해시 {Short(run.Hash)} ≠ 기준 {Short(baseline.Hash)}";
        if (!run.InitialHashes.SequenceEqual(baseline.InitialHashes) || !run.SampleHashes.SequenceEqual(baseline.SampleHashes)) return "반복별 초기/최종 상태 해시 불일치";
        if (run.NativeStatementsPreparedDuringMeasure != 0) return "측정 구간에서 Native statement 준비 발생";
        if (run.Issues != 0) return $"검증기 이슈 {run.Issues}건";
        return null;
    }

    static void PrepareNative(HotPathSession s, IEnumerable<TraceCommand> commands, HotResult r, bool prepareTick)
    {
        if (!(s is SqliteNativeSession)) return;
        // 측정 연결의 SQL 캐시를 미리 채운다. 자체 트랜잭션 대신 열린 틱에 참여하고 원상태로 복귀한다.
        s.BeginTick();
        try
        {
            foreach (var c in commands) TraceRunner.Run(s, c, r);
            if (prepareTick) ((IColdStore)s).AdvanceTick();
        }
        finally { s.RollbackTick(); }
    }

    static void CheckPrep(HotPathSession s, Step step, HotResult r)
    {
        foreach (var p in step.Prep)
        {
            TraceRunner.Run(s, p, r);
            if (r.Status != ColdCode.Ok) throw new InvalidOperationException($"측정 준비 {p.Name} 실패: {StatusName(r.Status)}");
        }
    }

    static MeasuredRun MeasureCold(EngineSpec e, List<Step> warm, List<Step> meas, string scratch, string initialHash)
    {
        var run = new MeasuredRun();
        try
        {
            var r = new HotResult();
            foreach (var st in warm)
                using (var s = e.Create()) { CheckPrep(s, st, r); TraceRunner.Run(s, st.Timed, r); }
            GC.Collect(); GC.WaitForPendingFinalizers();
            run.Issues = 0;
            foreach (var st in meas)
            {
                using (var s = e.Create()) // 독립 초기 상태. 적재·준비·검증은 측정 밖이다.
                {
                    long prepStart = Stopwatch.GetTimestamp();
                    PrepareNative(s, st.Prep.Concat(new[] { st.Timed }), r, false);
                    run.HydrationMs += s.HydrationMs;
                    run.PrepareMs += s.PrepareMs + (Stopwatch.GetTimestamp() - prepStart) * 1000.0 / Stopwatch.Frequency;
                    (run.WsAfterLoad, run.PrivAfterLoad) = ProcessMemory();
                    string restored = HashOf(s, scratch, out _, out int initialIssues);
                    if (restored != initialHash || initialIssues != 0) throw new InvalidOperationException("독립 초기 상태 또는 Native 준비 롤백 해시 불일치");
                    run.InitialHashes.Add(restored);
                    CheckPrep(s, st, r);
                    var native = s as SqliteNativeSession;
                    int preparedBefore = native?.ColdPreparedStatementCount ?? 0;
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    long a0 = Allocated(); long t0 = Stopwatch.GetTimestamp();
                    TraceRunner.Run(s, st.Timed, r);
                    long t1 = Stopwatch.GetTimestamp(); long a1 = Allocated();
                    run.GC0 += GC.CollectionCount(0) - g0; run.GC1 += GC.CollectionCount(1) - g1; run.GC2 += GC.CollectionCount(2) - g2;
                    run.NativeStatementsPreparedDuringMeasure += (native?.ColdPreparedStatementCount ?? 0) - preparedBefore;
                    run.Ms.Add((t1 - t0) * 1000.0 / Stopwatch.Frequency);
                    if (!recorderAvailable || a1 < a0) run.BytesValid = false; else run.Bytes += a1 - a0;
                    run.Results.Add(Snapshot(r));
                    run.Hash = HashOf(s, scratch, out _, out int issues);
                    run.Issues += issues;
                    run.SampleHashes.Add(run.Hash);
                }
            }
            run.HydrationMs /= Math.Max(1, meas.Count); run.PrepareMs /= Math.Max(1, meas.Count);
        }
        catch (Exception ex) { run.Error = ex.GetType().Name + ": " + ex.Message; }
        if (!run.BytesValid) run.Bytes = -1;
        return run;
    }

    static MeasuredRun MeasureMixed(EngineSpec e, MixedTrace warm, MixedTrace meas, string scratch, string initialHash)
    {
        var run = new MeasuredRun();
        try
        {
            var r = new HotResult();
            using (var s = e.Create())
                foreach (var tick in warm.Ticks) { s.BeginTick(); try { foreach (var c in tick) TraceRunner.Run(s, c, r); s.CommitTick(); } catch { s.RollbackTick(); throw; } }
            GC.Collect(); GC.WaitForPendingFinalizers();
            using (var s = e.Create())
            {
                long prepStart = Stopwatch.GetTimestamp();
                PrepareNative(s, meas.All, r, true);
                run.HydrationMs = s.HydrationMs; run.PrepareMs = s.PrepareMs + (Stopwatch.GetTimestamp() - prepStart) * 1000.0 / Stopwatch.Frequency;
                if (s is SqliteNativeSession && (HashOf(s, scratch, out _, out int initialIssues) != initialHash || initialIssues != 0))
                    throw new InvalidOperationException("Mixed Native 준비 롤백 해시 불일치");
                var native = s as SqliteNativeSession;
                int preparedBefore = native?.ColdPreparedStatementCount ?? 0;
                (run.WsAfterLoad, run.PrivAfterLoad) = ProcessMemory();
                int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                var snaps = new List<int[]>(meas.Commands);
                foreach (var tick in meas.Ticks)
                {
                    double ticks = 0; long alloc = 0;
                    long a0 = Allocated(); long t0 = Stopwatch.GetTimestamp();
                    s.BeginTick();
                    long t1 = Stopwatch.GetTimestamp(); long a1 = Allocated();
                    if (a1 < a0) run.BytesValid = false;
                    ticks += t1 - t0; alloc += a1 - a0;
                    try
                    {
                        for (int i = 0; i < tick.Length; i++)
                        {
                            a0 = Allocated(); t0 = Stopwatch.GetTimestamp();
                            TraceRunner.Run(s, tick[i], r);
                            t1 = Stopwatch.GetTimestamp(); a1 = Allocated();
                            if (a1 < a0) run.BytesValid = false;
                            ticks += t1 - t0; alloc += a1 - a0;
                            snaps.Add(Snapshot(r)); // 결과 대조용 복사는 틱 시간에서 제외한다
                        }
                        a0 = Allocated(); t0 = Stopwatch.GetTimestamp();
                        s.CommitTick();
                        t1 = Stopwatch.GetTimestamp(); a1 = Allocated();
                        if (a1 < a0) run.BytesValid = false;
                        ticks += t1 - t0; alloc += a1 - a0;
                    }
                    catch { s.RollbackTick(); throw; }
                    run.Ms.Add(ticks * 1000.0 / Stopwatch.Frequency);
                    if (!recorderAvailable || alloc < 0) run.BytesValid = false; else run.Bytes += alloc;
                }
                run.GC0 = GC.CollectionCount(0) - g0; run.GC1 = GC.CollectionCount(1) - g1; run.GC2 = GC.CollectionCount(2) - g2;
                run.NativeStatementsPreparedDuringMeasure = (native?.ColdPreparedStatementCount ?? 0) - preparedBefore;
                run.Results = snaps;
                run.Hash = HashOf(s, scratch, out var state, out run.Issues);
                if (state.Runtime.World.CurrentTick != meas.Ticks.Length) throw new InvalidOperationException($"CurrentTick {state.Runtime.World.CurrentTick} ≠ {meas.Ticks.Length}");
            }
        }
        catch (Exception ex) { run.Error = ex.GetType().Name + ": " + ex.Message; }
        if (!run.BytesValid) run.Bytes = -1;
        return run;
    }

    // ---------------- 환경·보고 ----------------

    static JObject CaptureEnvironment(Dictionary<string, string> args, string inputRoot, Options opt, string source)
    {
        gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        long r0 = gcRecorder.CurrentValue;
        var probe = new byte[1 << 20];
        long r1 = gcRecorder.CurrentValue;
        GC.KeepAlive(probe);
        long noise = 0;
        for (int i = 0; i < 1000; i++) { long n0 = gcRecorder.CurrentValue; long n1 = gcRecorder.CurrentValue; noise += Math.Max(0, n1 - n0); }
        recorderNoisePer1000 = noise;
        recorderAvailable = gcRecorder.Valid && r1 - r0 >= 1 << 20 && r1 - r0 <= (1 << 20) + (256 << 10);
        Log($"[Phase5] ProfilerRecorder \"GC Allocated In Frame\" 자체 점검: 1MiB → {r1 - r0} bytes, 빈 구간 1000개 합계 {noise} bytes ({(recorderAvailable ? "사용" : "Unavailable")})");
        string sqliteVersion;
        using (var db = new SQLiteConnection(":memory:")) sqliteVersion = db.ExecuteScalar<string>("SELECT sqlite_version()");
        var (ws, pv) = ProcessMemory();
        return new JObject
        {
            ["RunId"] = runId, ["Source"] = source, ["StartedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["UnityVersion"] = Application.unityVersion, ["BatchMode"] = Application.isBatchMode, ["OS"] = SystemInfo.operatingSystem, ["Cpu"] = SystemInfo.processorType,
            ["CpuCount"] = SystemInfo.processorCount, ["SystemMemoryMB"] = SystemInfo.systemMemorySize, ["Pid"] = Process.GetCurrentProcess().Id,
            ["StopwatchFrequency"] = Stopwatch.Frequency, ["SqliteVersion"] = sqliteVersion, ["LiteDbVersion"] = typeof(LiteDatabase).Assembly.GetName().Version.ToString(),
            ["AllocationCounter"] = recorderAvailable ? $"ProfilerRecorder(Memory, \"GC Allocated In Frame\"), 명령 호출 구간 합계. 프로세스 전체 카운터(빈 구간 1000개 잡음 {recorderNoisePer1000} bytes). GetAllocatedBytesForCurrentThread는 Unity Mono에서 0" : "Unavailable",
            ["ProcessWorkingSetAtStart"] = ws, ["ProcessPrivateBytesAtStart"] = pv, ["InputRoot"] = inputRoot, ["Seed"] = Seed, ["MasterProfile"] = "RuntimeDefaultV1", ["Distribution"] = "FixedV1",
            ["WorkloadSeed"] = HotWorkload.WorkloadSeed, ["Mode"] = opt.Mode, ["ColdWarmup"] = opt.ColdWarmup, ["ColdMeasure"] = opt.ColdMeasure, ["MixedWarmup"] = opt.MixedWarmup, ["MixedMeasure"] = opt.MixedMeasure,
            ["CommandsPerTick"] = opt.Profile.CommandsPerTick, ["ActiveEntities"] = opt.Profile.Active, ["MixedTransactionMode"] = "PerTick",
            ["IndexProfile"] = HotPathSession.IndexProfile + ": PK + Transform(zone_id) 보조 인덱스. Cold 전용 추가 인덱스 없음 (소유자·상태·파티 조회는 기본 키/제약 또는 전체 스캔)",
            ["ColdRepetition"] = "매 반복 독립 초기 상태 재적재, Native statement 사전 실행 후 롤백 및 초기 해시 확인, 준비 명령·적재·검증은 측정 밖. 반복별 최종 해시 대조",
            ["MixedTimingRule"] = "틱 시간 = BeginTick + 명령 실행 + CommitTick(CurrentTick 갱신 포함). 결과 대조용 복사·해시·내보내기는 제외",
            ["Arguments"] = JObject.FromObject(args),
        };
    }

    static string Markdown(JObject report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Phase 5 Cold-Path·Mixed-Path 검증 보고 — {report["RunId"]}\n");
        sb.AppendLine($"통과 {report["Passed"]}, 실패 {report["Failed"]}. {report["Note"]}\n");
        var env = (JObject)report["Environment"];
        sb.AppendLine($"- Unity {env["UnityVersion"]}, {env["OS"]}, {env["Cpu"]} ({env["CpuCount"]}코어), SQLite {env["SqliteVersion"]}, LiteDB {env["LiteDbVersion"]}");
        sb.AppendLine($"- 할당 카운터: {env["AllocationCounter"]}");
        sb.AppendLine($"- Seed {env["Seed"]}, WorkloadSeed {env["WorkloadSeed"]}, Cold 워밍업/측정 {env["ColdWarmup"]}/{env["ColdMeasure"]}, Mixed 워밍업/측정 {env["MixedWarmup"]}/{env["MixedMeasure"]}틱, {env["CommandsPerTick"]}명령/틱, 활성 {env["ActiveEntities"]}, {env["MixedTransactionMode"]}, {env["IndexProfile"]}\n");
        foreach (JObject d in report["Datasets"])
        {
            sb.AppendLine($"## {d["Scale"]} / {d["Complexity"]} / {d["Distribution"]} — `{d["DatasetId"]}`\n");
            sb.AppendLine($"초기 Canonical 해시 `{d["InitialCanonicalHash"]}`, 원본 보존 {d["SourcesPreserved"]}\n");
            if (d["Verification"] is JObject v)
            {
                var rows = v["ColdOperations"].Concat(v["Mixed"]).Cast<JObject>().ToList();
                sb.AppendLine("### 정합성\n\n| 연산 | 엔진/Shape | 상태 | 명령 | 비고 |\n| --- | --- | --- | ---: | --- |");
                foreach (var r in rows) sb.AppendLine($"| {r["Op"]} | {r["Engine"]}/{r["Shape"]} | {r["Status"]} | {r["Commands"]} | {r["Problem"]} |");
                sb.AppendLine();
            }
            foreach (string key in new[] { "Regression", "ContractFixture" })
            {
                if (!(d[key] is JArray regression)) continue;
                sb.AppendLine($"### {key}\n\n| 검증 | 엔진/Shape | 상태 | 비고 |\n| --- | --- | --- | --- |");
                foreach (var r in regression) sb.AppendLine($"| {r["Test"]} | {r["Engine"]}/{r["Shape"]} | {r["Status"]} | {r["Problem"]} |");
                sb.AppendLine();
            }
            if (d["Measurement"] is JObject m && m["Cold"] != null)
            {
                sb.AppendLine("### Cold 측정\n\n| 연산 | 엔진/Shape | 상태 | 평균 ms | P95 | P99 | Max | ops/s | B/op | GC |\n| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
                foreach (JObject r in m["Cold"])
                {
                    var s = r["Stats"] as JObject;
                    sb.AppendLine($"| {r["Op"]} | {r["Engine"]}/{r["Shape"]} | {r["Status"]} | {Num(s?["AverageMs"], "F4")} | {Num(s?["P95Ms"], "F4")} | {Num(s?["P99Ms"], "F4")} | {Num(s?["MaxMs"], "F4")} | {Num(r["OpsPerSecond"], "F0")} | {Num(r["ManagedBytesPerOp"], "F0")} | {r["GC"]} |");
                }
                sb.AppendLine();
                sb.AppendLine($"### Mixed 측정 (구성 {m["MixedComposition"]})\n\n| 엔진/Shape | 상태 | 틱 평균 ms | P95 | P99 | Max | 예산 점유(평균) | 예산 점유(P99) | 기한 초과 | B/tick | GC |\n| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: | --- |");
                foreach (JObject r in m["Mixed"])
                {
                    var s = r["TickStats"] as JObject;
                    sb.AppendLine($"| {r["Engine"]}/{r["Shape"]} | {r["Status"]} | {Num(s?["AverageMs"], "F3")} | {Num(s?["P95Ms"], "F3")} | {Num(s?["P99Ms"], "F3")} | {Num(s?["MaxMs"], "F3")} | {Num(r["FrameBudgetShareAvg"], "P1")} | {Num(r["FrameBudgetShareP99"], "P1")} | {r["DeadlineMissCount"]}/{r["Ticks"]} | {Num(r["ManagedBytesPerTick"], "F0")} | {r["GC"]} |");
                }
                sb.AppendLine();
            }
        }
        return sb.ToString();
    }

    static string Num(JToken t, string format) => t == null || t.Type == JTokenType.Null ? "-" : t.Type == JTokenType.String ? (string)t : t.Value<double>().ToString(format, CultureInfo.InvariantCulture);

    // ---------------- 공통 ----------------

    static void Check(bool condition, string message)
    {
        if (condition) passed++; else failed++;
        Log((condition ? "  [PASS] " : "  [FAIL] ") + message);
    }

    static void Log(string line)
    {
        log.AppendLine(line);
        if (logPath != null) File.AppendAllText(logPath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    static string Short(string hash) => hash == null ? "null" : hash.Substring(0, Math.Min(12, hash.Length));

    static Dictionary<string, string> Args()
    {
        var a = Environment.GetCommandLineArgs();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < a.Length - 1; i++)
            if (a[i].StartsWith("-sme5", StringComparison.OrdinalIgnoreCase)) map[a[i].Substring(5)] = a[i + 1];
        return map;
    }

    static string Arg(Dictionary<string, string> a, string key, string fallback) => a.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    static List<T> Parse<T>(string csv) where T : struct
    {
        var list = new List<T>();
        foreach (var part in csv.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string p = part.Trim();
            if (!Enum.TryParse(p, false, out T v) || !Enum.IsDefined(typeof(T), v) || int.TryParse(p, out _)) throw new ArgumentException($"{typeof(T).Name} 값 '{p}' 해석 불가");
            if (!list.Contains(v)) list.Add(v);
        }
        if (list.Count == 0) throw new ArgumentException($"{typeof(T).Name} 선택이 비어 있음");
        return list;
    }

    static int PositiveInt(string s, string name, bool allowZero = false)
    {
        if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < (allowZero ? 0 : 1) || v > 1_000_000) throw new ArgumentException($"-sme5{name} 값 '{s}'이 올바르지 않음");
        return v;
    }

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');
    static bool IsInside(string root, string path) => (Full(path) + Path.DirectorySeparatorChar).StartsWith(Full(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    static bool Overlaps(string a, string b) => IsInside(a, b) || IsInside(b, a);

    static string Sha256(string path)
    {
        using (var sha = SHA256.Create())
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessMemoryCountersEx
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool K32GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCountersEx counters, uint size);

    static (long WorkingSet, long Private) ProcessMemory()
    {
        try
        {
            var c = new ProcessMemoryCountersEx { cb = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>() };
            using (var p = Process.GetCurrentProcess())
                if (K32GetProcessMemoryInfo(p.Handle, out c, c.cb)) return ((long)c.WorkingSetSize.ToUInt64(), (long)c.PrivateUsage.ToUInt64());
        }
        catch (Exception) { }
        return (-1, -1);
    }
}
