using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using LiteDB;
using Newtonsoft.Json;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 3.5 LiteDB × Sparse 검증. 시스템 임시 폴더 아래 자체 루트만 사용하고 끝나면 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase35Validation.RunPhase35 -logFile <log>
/// </summary>
public static class ResearchDataPhase35Validation
{
    const ulong ExpectedRandomStateSeed42 = 0xD0B9BC28F45715F1UL;
    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const V2StorageFormat Sql = V2StorageFormat.SQLite, Lite = V2StorageFormat.LiteDB;
    const DataShape Sparse = DataShape.Sparse, Rel = DataShape.Relational, Doc = DataShape.Document;
    const string Entities = LiteDbSparseMapper.EntityCollection, Attrs = LiteDbSparseMapper.AttributesField;
    const int FreeAttributeId = 77;

    static readonly Dictionary<(DataComplexity, DistributionProfile), (string Hash, long Physical, long Eav)> Expected =
        new Dictionary<(DataComplexity, DistributionProfile), (string, long, long)>
        {
            [(C1, Fixed)] = ("f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d", 5802, 0),
            [(C1, Weighted)] = ("f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d", 5802, 0),
            [(C2, Fixed)] = ("43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc", 15402, 0),
            [(C2, Weighted)] = ("254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787", 15259, 0),
            [(C3, Fixed)] = ("8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd", 22852, 800),
            [(C3, Weighted)] = ("afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca", 22709, 800),
        };

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string tempRoot;

    public static void RunPhase35()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME35_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3.5] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunSupport();
            var matrix = RunMatrix();
            RunDocumentShape(matrix);
            RunFixtures();
            RunPresence();
            RunKeyAndReference(matrix);
            RunBsonAndTamper(matrix);
            RunDuplicateBsonKeys(matrix);
            RunPublish(matrix);
            log.AppendLine($"[Phase3.5] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.5] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3.5] 임시 폴더 정리 실패: " + ex.Message); }
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 공통 ----------------

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static string Short(string s, int n = 170) => s == null ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…");

    static void ExpectStage(string name, V2BuildStage expected, Action action)
    {
        try
        {
            action();
            Check(name, false, "예외 없음");
        }
        catch (V2ArtifactException ex)
        {
            Check(name, ex.Stage == expected, $"Stage {ex.Stage}: {ex.Message}");
            if (ex.Stage == expected) log.AppendLine("      ↳ " + Short(ex.Message.Replace('\n', ' ')));
        }
        catch (Exception ex)
        {
            Check(name, false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    static bool Throws(Action action, out Exception error)
    {
        try { action(); error = null; return false; }
        catch (Exception ex) { error = ex; return true; }
    }

    static CanonicalDataSpec Spec(DataScale scale, DataComplexity c, DistributionProfile d = Fixed, int seed = 42) =>
        new CanonicalDataSpec { RuntimeScale = scale, Complexity = c, Distribution = d, DataSeed = seed };

    static string NewRoot(string label)
    {
        var dir = Path.Combine(tempRoot, label + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string FileSha(string path)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
    }

    static string CopyArtifact(string root, V2Artifact a, string dstRoot)
    {
        string dst = Path.Combine(dstRoot, Path.GetRelativePath(root, a.Directory));
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(a.Directory)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        return dst;
    }

    static string DbIn(string dir) => Directory.GetFiles(dir, "*" + V2DatasetPath.DbExtension).Single();
    static string ManifestIn(string dir) => Directory.GetFiles(dir, "*" + V2DatasetPath.ManifestExtension).Single();
    static string Hash(CanonicalDataSet d) => CanonicalStateHash.Compute(d);
    static string CountsJson(LogicalRecordCounts c) => JsonConvert.SerializeObject(c);
    static LiteDatabase OpenWritable(string path) => new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct });
    static LiteDatabase OpenReadOnly(string path) => new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct, ReadOnly = true });
    static string Key(int id) => LiteDbSparseMapper.AttributeKey(id);

    static V2ArtifactHeader DummyHeader(CanonicalDataSet ds) => new V2ArtifactHeader
    {
        DatasetId = "v2-" + new string('0', 64),
        CanonicalStateHash = new string('0', 64),
        SchemaVersion = CanonicalDataSet.SchemaVersion,
        GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
        HashFormatVersion = CanonicalStateHash.FormatVersion,
        StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
        Complexity = ds.Complexity.ToString(),
        Shape = Sparse.ToString(),
        Format = Lite.ToString(),
    };

    /// <summary>저수준 Write 후 연결을 닫고 새 읽기 전용 Direct 연결의 Read로 복원한다.</summary>
    static V2ReadBack DirectRoundTrip(CanonicalDataSet ds, string label, out string path)
    {
        path = Path.Combine(NewRoot("rt"), label + ".db");
        var b = new LiteDbSparseV2FormatBuilder();
        b.Write(ds, DummyHeader(ds), path, CancellationToken.None, null);
        return b.Read(path);
    }

    sealed class Set
    {
        public string Root;
        public CanonicalGenerationResult Source;
        public CanonicalDataSpec Spec;
        public V2Artifact Sparse;
    }

    // ---------------- 1. 지원 조합·Editor ----------------

    static void RunSupport()
    {
        log.AppendLine("[Phase3.5] 1. 지원 조합·Editor 선택");
        Check("LiteDB × Sparse 지원", V2DatasetBuilder.IsSupported(Lite, Sparse));
        Check("기존 다섯 조합 계속 지원",
            V2DatasetBuilder.IsSupported(Sql, Rel) && V2DatasetBuilder.IsSupported(Sql, Doc) && V2DatasetBuilder.IsSupported(Sql, Sparse) &&
            V2DatasetBuilder.IsSupported(Lite, Rel) && V2DatasetBuilder.IsSupported(Lite, Doc));
        // 모든 실제 조합이 지원되므로 Unsupported 경로는 정의되지 않은 Shape·Format으로 확인한다.
        var res = CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1));
        foreach (var (f, s) in new[] { (Lite, (DataShape)99), ((V2StorageFormat)99, Sparse) })
        {
            string root = NewRoot("unsup");
            ExpectStage($"정의되지 않은 {f} × {s} 빌드 → Unsupported (쓰기 전)", V2BuildStage.Unsupported, () => V2DatasetBuilder.Build(res, Spec(DataScale.S100, C1), f, s, root));
            Check($"정의되지 않은 {f} × {s} 출력 없음", !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName)));
        }

        var picked = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Sparse);
        Check("Editor: LiteDB + Sparse → (LiteDB, Sparse) 한 조합", picked.SequenceEqual(new[] { (Lite, Sparse) }), string.Join(", ", picked));
        Check("Editor: SQLite + Sparse → (SQLite, Sparse) 한 조합", V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Sparse).SequenceEqual(new[] { (Sql, Sparse) }));
        Check("Editor: LiteDB + All Shapes → 세 조합", V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.All).Length == 3);
        var all = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All);
        Check("Editor: 전체 선택 → 여섯 조합", all.Length == 6 && all.Distinct().Count() == 6, string.Join(", ", all));

        var publicMembers = typeof(LiteDbSparseMapper).GetMembers(BindingFlags.Public | BindingFlags.Static);
        Check("LiteDbSparseMapper 공개 API에 변경 가능한 스키마(RelationalTable·배열·List) 없음",
            publicMembers.OfType<FieldInfo>().All(f => f.IsLiteral) &&
            publicMembers.OfType<PropertyInfo>().All(p => p.PropertyType == typeof(IEnumerable<string>)) &&
            typeof(LiteDbSparseV2FormatBuilder).GetMembers(BindingFlags.Public | BindingFlags.Static).Length == 0);
        Check("기대 물리 키 23개 (v2_entity_attribute 없음)",
            new LiteDbSparseV2FormatBuilder().ExpectedPhysicalCounts(res.Manifest.LogicalRecordCounts) is var keys && keys.Count == 23 && !keys.ContainsKey(SparseMapper.AttributeTable));
    }

    // ---------------- 2. S100 매트릭스 ----------------

    static Dictionary<(DataComplexity, DistributionProfile), Set> RunMatrix()
    {
        log.AppendLine("[Phase3.5] 2. S100 Seed 42 여섯 요청 (LiteDB Sparse 발행 + 기존 다섯 조합 대조)");
        var sets = new Dictionary<(DataComplexity, DistributionProfile), Set>();
        string root = NewRoot("mx");
        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            string tag = $"S100/{c}/{d}";
            var spec = Spec(DataScale.S100, c, d);
            var res = CanonicalDataGenerator.Generate(spec);
            string logicalBefore = res.Manifest.ToJson();
            var set = new Set { Root = root, Source = res, Spec = spec };
            V2Artifact[] others;
            try
            {
                set.Sparse = V2DatasetBuilder.Build(res, spec, Lite, Sparse, root);
                others = new[]
                {
                    V2DatasetBuilder.Build(res, spec, Sql, Rel, root), V2DatasetBuilder.Build(res, spec, Sql, Doc, root), V2DatasetBuilder.Build(res, spec, Sql, Sparse, root),
                    V2DatasetBuilder.Build(res, spec, Lite, Rel, root), V2DatasetBuilder.Build(res, spec, Lite, Doc, root),
                };
            }
            catch (Exception ex) { Check($"{tag} 여섯 조합 빌드", false, ex.Message); continue; }
            sets[(c, d)] = set;

            V2Artifact a = null;
            bool reopened = !Throws(() => a = V2DatasetBuilder.VerifyPublished(set.Sparse.Directory, Lite, Sparse), out var err);
            Check($"{tag} 반환 후 VerifyPublished 재개방", reopened, err?.Message);
            if (!reopened) continue;

            var m = a.Manifest;
            var lc = res.Manifest.LogicalRecordCounts;
            var exp = Expected[(c, d)];
            long physical = m.PhysicalRecordCounts.Values.Sum();
            Check($"{tag} 재개방 해시 = 원본 = Manifest = Phase 3.4 기준",
                a.RestoredHash == res.Manifest.CanonicalStateHash && a.RestoredHash == Hash(a.Restored) && a.RestoredHash == exp.Hash && m.CanonicalStateHash == exp.Hash, a.RestoredHash);
            Check($"{tag} 기존 다섯 조합과 DatasetId·해시·논리 건수 동일",
                others.All(o => o.Manifest.DatasetId == m.DatasetId && o.RestoredHash == a.RestoredHash && CountsJson(o.Manifest.LogicalRecordCounts) == CountsJson(m.LogicalRecordCounts)));
            Check($"{tag} 복원 모델별 논리 건수 = 논리 Manifest (EntityAttribute {exp.Eav})",
                CountsJson(CanonicalDataGenerator.CountRecords(a.Restored)) == CountsJson(lc) && CountsJson(m.LogicalRecordCounts) == CountsJson(lc) && lc.EntityAttribute == exp.Eav);
            Check($"{tag} Manifest LiteDB/Sparse/StorageSchemaVersion 1", m.Format == "LiteDB" && m.Shape == "Sparse" && m.StorageSchemaVersion == 1);
            var expectedPhysical = new LiteDbSparseV2FormatBuilder().ExpectedPhysicalCounts(lc);
            Check($"{tag} 물리 컬렉션 23개 = 기대 문서 수, 합계 {exp.Physical} = M+R-EAV+1, v2_entity_attribute 키 없음",
                m.PhysicalRecordCounts.Count == 23 && expectedPhysical.All(kv => m.PhysicalRecordCounts[kv.Key] == kv.Value) && !m.PhysicalRecordCounts.ContainsKey(SparseMapper.AttributeTable) &&
                physical == exp.Physical && physical == lc.MasterTotal + lc.RuntimeTotal - lc.EntityAttribute + 1, $"{physical}");
            Check($"{tag} DataSourceSize = 실제 DB 바이트, 파일 2개 (로그·staging 없음)",
                m.DataSourceSize == new FileInfo(a.DbPath).Length && Directory.GetFileSystemEntries(a.Directory).Length == 2);
            Check($"{tag} 경로 V2/LiteDB/Sparse/S100/<DatasetId>/GameData_V2_S100_{c}_Sparse.db",
                a.Directory.EndsWith(Path.Combine("V2", "LiteDB", "Sparse", "S100", m.DatasetId)) && Path.GetFileName(a.DbPath) == $"GameData_V2_S100_{c}_Sparse.db");
            Check($"{tag} 원본 논리 Manifest 불변", res.Manifest.ToJson() == logicalBefore && res.Manifest.Shape == null && res.Manifest.PhysicalRecordCounts == null);
            Check($"{tag} 복원 RandomState 상위 비트 보존", a.Restored.Runtime.World.RandomState == ExpectedRandomStateSeed42);
            log.AppendLine($"    {tag}: Id {m.DatasetId}, 해시 {a.RestoredHash}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal} (EAV {lc.EntityAttribute}), 물리 {physical} (Entity {m.PhysicalRecordCounts[Entities]}), 크기 {m.DataSourceSize:N0} B");
        }
        Check("LiteDB Sparse 6개 발행, 경로 서로 다름", sets.Count == 6 && sets.Values.Select(s => s.Sparse.Directory).Distinct().Count() == 6);
        if (sets.TryGetValue((C1, Fixed), out var f1) && sets.TryGetValue((C1, Weighted), out var w1))
            Check("C1 Fixed/Weighted: 해시는 같고 DatasetId·경로는 다름",
                f1.Sparse.RestoredHash == w1.Sparse.RestoredHash && f1.Sparse.Manifest.DatasetId != w1.Sparse.Manifest.DatasetId && f1.Sparse.Directory != w1.Sparse.Directory);
        return sets;
    }

    // ---------------- 3. 실제 문서 구조 ----------------

    static void RunDocumentShape(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.5] 3. 실제 문서 구조 (읽기 전용 Direct 재개방)");
        if (!sets.TryGetValue((C3, Fixed), out var c3) || !sets.TryGetValue((C2, Fixed), out var c2)) { Check("기준 아티팩트 존재", false); return; }
        var attrs = c3.Source.DataSet.Runtime.Attributes;
        using (var db = OpenReadOnly(c3.Sparse.DbPath))
        {
            var names = db.GetCollectionNames().ToList();
            Check("C3: v2_entity_attribute 컬렉션 없음, 컬렉션은 허용 목록 안", !names.Contains(SparseMapper.AttributeTable) && names.All(n => LiteDbSparseMapper.AllCollections.Contains(n)), string.Join(", ", names));
            var entities = db.GetCollection(Entities).FindAll().ToList();
            Check("C3: 모든 Entity 문서에 Int32 _id = entity_id와 attributes Document",
                entities.Count == 100 && entities.All(e => e["_id"].Type == BsonType.Int32 && e["_id"].AsInt32 == e["entity_id"].AsInt32 &&
                    e.Keys.Contains(Attrs) && e[Attrs].Type == BsonType.Document));
            Check("C3: attributes 필드 총 800개 = Canonical EntityAttribute",
                entities.Sum(e => e[Attrs].AsDocument.Count) == attrs.Count);
            var typeMap = new Dictionary<AttributeValueType, BsonType>
            {
                [AttributeValueType.Integer] = BsonType.Int64, [AttributeValueType.Real] = BsonType.Double,
                [AttributeValueType.Text] = BsonType.String, [AttributeValueType.Boolean] = BsonType.Boolean,
            };
            var byId = entities.ToDictionary(e => e["_id"].AsInt32);
            Check("C3: 각 속성의 실제 BsonType = 논리 타입, 키 a_ + D10",
                attrs.All(x => byId[x.EntityId][Attrs].AsDocument.TryGetValue(Key(x.AttributeId), out var v) && v.Type == typeMap[x.ValueType]) &&
                entities.All(e => e[Attrs].AsDocument.Keys.All(k => k.Length == 12 && k.StartsWith("a_", StringComparison.Ordinal))));
            var loot = attrs.FirstOrDefault(x => x.AttributeId == EntityAttribute.LootTableAttributeId);
            Check("C3: 예약 키 a_0000000005 = BSON Int64", loot != null && byId[loot.EntityId][Attrs]["a_0000000005"].Type == BsonType.Int64);
            var idx = db.GetCollection("$indexes").FindAll().ToList();
            Check("C3: 장비 uq_instance_id 유니크 인덱스, Entity에는 _id 인덱스만",
                idx.Any(i => i["collection"].AsString == LiteDbRelationalMapper.EquipmentCollection && i["name"].AsString == LiteDbRelationalMapper.EquipmentIndexName && i["unique"].AsBoolean) &&
                idx.Where(i => i["collection"].AsString == Entities).Select(i => i["name"].AsString).SequenceEqual(new[] { "_id" }));
        }
        using (var db = OpenReadOnly(c2.Sparse.DbPath))
            Check("C2: 모든 Entity의 attributes는 빈 Document",
                db.GetCollection(Entities).FindAll().All(e => e[Attrs].Type == BsonType.Document && e[Attrs].AsDocument.Count == 0));
    }

    // ---------------- 4. 수동·경계 fixture ----------------

    static void RunFixtures()
    {
        log.AppendLine("[Phase3.5] 4. 수동·경계 fixture (저수준 Write → 닫기 → 읽기 전용 Read)");
        foreach (var c in new[] { C1, C2, C3 })
        {
            var src = ResearchDataValidation.BuildFixture(c);
            V2ReadBack rb = null;
            bool ok = !Throws(() => rb = DirectRoundTrip(src, $"p1_{c}", out _), out var err);
            Check($"Phase 1 fixture {c}: 해시·모델별 건수 일치, 물리 키 23개", ok && Hash(rb.Data) == Hash(src) &&
                CountsJson(CanonicalDataGenerator.CountRecords(rb.Data)) == CountsJson(CanonicalDataGenerator.CountRecords(src)) &&
                rb.PhysicalCounts.Count == 23 && !rb.PhysicalCounts.ContainsKey(SparseMapper.AttributeTable), err?.Message);
        }

        var b = ResearchDataPhase3Validation.BoundaryFixture();
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 14, AttributeValueType.Text, 0L, 0d, "2026-12-17T09:00:00+09:00"));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 19, AttributeValueType.Real, 0L, double.Epsilon, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 20, AttributeValueType.Real, 0L, double.MaxValue, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 21, AttributeValueType.Real, 0L, -double.MaxValue, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 22, AttributeValueType.Text, 0L, 0d, "a\0b"));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 23, AttributeValueType.Text, 0L, 0d, "\0"));
        string multiPageText = new string('한', 9000);
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 24, AttributeValueType.Text, 0L, 0d, multiPageText));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, int.MaxValue, AttributeValueType.Boolean, 1L, 0d, null));
        var issues = CanonicalStateValidator.Validate(b);
        Check("경계 fixture 자체 유효 (U+0000·int.MaxValue 키 포함)", issues.Count == 0, string.Join("; ", issues.Take(5)));

        V2ReadBack back = null;
        string dbPath = null;
        if (Throws(() => back = DirectRoundTrip(b, "boundary", out dbPath), out var e)) { Check("경계 fixture 파일 왕복", false, e.Message); return; }
        var d = back.Data;
        var w = d.Runtime.World;
        EntityAttribute A(int entity, int key) => d.Runtime.Attributes.FirstOrDefault(x => x.EntityId == entity && x.AttributeId == key);
        Check("경계: 해시·모델별 건수 일치", Hash(d) == Hash(b) && CountsJson(CanonicalDataGenerator.CountRecords(d)) == CountsJson(CanonicalDataGenerator.CountRecords(b)));
        Check("경계: Tick 5e9·Turn 7·다음 ID·PRNG 0x8000000000000001",
            w.CurrentTick == 5_000_000_000L && w.CurrentTurn == 7 && w.NextEntityId == 1001 && w.NextInventoryInstanceId == 1001 && w.RandomState == 0x8000_0000_0000_0001UL);
        Check("경계: 비연속 Entity {1,2,1000}·Inventory {101,102,103,1000}·복합 키 행",
            d.Runtime.Entities.Select(x => x.EntityId).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 1000 }) &&
            d.Runtime.Inventory.Select(x => x.InstanceId).OrderBy(x => x).SequenceEqual(new[] { 101, 102, 103, 1000 }) &&
            d.Runtime.Equipment.Count == 2 && d.Runtime.Relations.Count == 2 && d.Runtime.PartyMembers.Count == 2);
        Check("경계: 정확한 Single 좌표·HP 0/false",
            d.Runtime.Transforms.Single(t => t.EntityId == 1000) is var t1 && t1.PosX == 123.456f && t1.PosY == -0.0625f && t1.PosZ == 1e-7f &&
            d.Runtime.Entities.Single(x => x.EntityId == 2) is var e2 && e2.CurrentHp == 0 && !e2.IsAlive);
        Check("경계: Int64 Min·Max·-1, Real Epsilon·±MaxValue·-1.5e300",
            A(1000, 6)?.IntValue == long.MinValue && A(1000, 7)?.IntValue == long.MaxValue && A(1000, 13)?.IntValue == -1L &&
            A(1000, 19)?.RealValue == double.Epsilon && A(1000, 20)?.RealValue == double.MaxValue && A(1000, 21)?.RealValue == -double.MaxValue && A(1000, 12)?.RealValue == -1.5e300);
        Check("경계: 빈 문자열·공백·앞뒤 공백·한글/보조 평면·날짜 모양·내장 U+0000",
            A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞" &&
            A(1000, 14)?.TextValue == "2026-12-17T09:00:00+09:00" && A(1000, 22)?.TextValue == "a\0b" && A(1000, 23)?.TextValue == "\0");
        Check("경계: int.MaxValue Attribute ID → 키 a_2147483647", A(1000, int.MaxValue)?.IntValue == 1L && A(1000, int.MaxValue)?.ValueType == AttributeValueType.Boolean);
        Check("경계: 여러 LiteDB 데이터 페이지에 걸친 BSON 문서 왕복", A(1000, 24)?.TextValue == multiPageText);
        using (var db = OpenReadOnly(dbPath))
        {
            var e1000 = db.GetCollection(Entities).FindById(1000);
            var at = e1000[Attrs].AsDocument;
            Check("경계 BSON: a_2147483647 Boolean, a_0000000006 Int64, a_0000000019 Double, a_0000000022 String(3자)",
                at["a_2147483647"].Type == BsonType.Boolean && at["a_0000000006"].Type == BsonType.Int64 && at["a_0000000006"].AsInt64 == long.MinValue &&
                at["a_0000000019"].Type == BsonType.Double && at["a_0000000022"].Type == BsonType.String && at["a_0000000022"].AsString.Length == 3);
            var world = db.GetCollection("v2_world_state").FindById(1);
            Check("경계 BSON: Tick Int64·random_state Binary 8바이트 little-endian",
                world["current_tick"].Type == BsonType.Int64 && world["random_state"].Type == BsonType.Binary && world["random_state"].AsBinary.SequenceEqual(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0x80 }));
        }

        // 입력 순서가 바뀌어도 같은 해시
        var reversed = ResearchDataPhase3Validation.BoundaryFixture();
        reversed.Runtime.Entities.Reverse();
        reversed.Runtime.Attributes.Reverse();
        reversed.Runtime.Inventory.Reverse();
        Check("Canonical 입력 열거 순서 역전 → 같은 해시", !Throws(() => back = DirectRoundTrip(reversed, "rev", out _), out var re) &&
            Hash(back.Data) == Hash(ResearchDataPhase3Validation.BoundaryFixture()), re?.Message);

        // 쓰기 전 거부: 파일을 만들지 않는다.
        void RejectBeforeWrite(string name, Action<CanonicalDataSet> edit)
        {
            var bad = ResearchDataValidation.BuildFixture(C3);
            edit(bad);
            string badPath = Path.Combine(NewRoot("bad"), "bad.db");
            bool threw = Throws(() => new LiteDbSparseV2FormatBuilder().Write(bad, DummyHeader(bad), badPath, CancellationToken.None, null), out var be);
            Check($"{name} → 쓰기 전 거부, 파일 없음", threw && !File.Exists(badPath), be?.Message ?? "예외 없음");
            if (threw) log.AppendLine("      ↳ " + Short(be.Message));
        }
        RejectBeforeWrite("원본 Text(null)", x => x.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = null);
        RejectBeforeWrite("원본 Text 고립 surrogate", x => x.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = "x\uD800");
        RejectBeforeWrite("원본 중복 속성 키", x => x.Runtime.Attributes.Add(new EntityAttribute(1, 1, AttributeValueType.Integer, 9L, 0d, null)));
    }

    // ---------------- 5. 키 존재와 값 ----------------

    static void RunPresence()
    {
        log.AppendLine($"[Phase3.5] 5. 키 존재와 값 (Entity 1, {Key(FreeAttributeId)}, 실제 파일)");
        var expr = BsonExpression.Create($"$.{Attrs}.{Key(FreeAttributeId)}");
        var variants = new (string Name, EntityAttribute Attr, BsonType? Type)[]
        {
            ("부재", null, null),
            ("Int64(0)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 0L, 0d, null), BsonType.Int64),
            ("Double(0)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Real, 0L, 0d, null), BsonType.Double),
            ("Boolean(false)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Boolean, 0L, 0d, null), BsonType.Boolean),
            ("String(\"\")", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Text, 0L, 0d, ""), BsonType.String),
        };
        var hashes = new List<string>();
        foreach (var (name, attr, type) in variants)
        {
            var src = ResearchDataValidation.BuildFixture(C3);
            if (attr != null) src.Runtime.Attributes.Add(attr);
            V2ReadBack rb = null;
            string path = null;
            if (Throws(() => rb = DirectRoundTrip(src, "presence", out path), out var err)) { Check($"{name} 파일 왕복", false, err.Message); continue; }
            BsonDocument entity;
            using (var db = OpenReadOnly(path)) entity = db.GetCollection(Entities).FindById(1);
            bool present = entity[Attrs].AsDocument.Keys.Contains(Key(FreeAttributeId));
            var value = expr.ExecuteScalar(entity, (Collation)null);
            bool fileOk = attr == null ? !present : present && value.Type == type;
            var restored = rb.Data.Runtime.Attributes.FirstOrDefault(x => x.EntityId == 1 && x.AttributeId == FreeAttributeId);
            bool valueOk = attr == null ? restored == null :
                restored != null && restored.ValueType == attr.ValueType && restored.IntValue == attr.IntValue && restored.RealValue == attr.RealValue && restored.TextValue == attr.TextValue;
            Check($"{name}: $.{Attrs}.{Key(FreeAttributeId)} {(attr == null ? "키 없음" : type.ToString())}·복원 값·자기 원본 해시", fileOk && valueOk && Hash(rb.Data) == Hash(src),
                $"present={present}, {value?.Type}");
            hashes.Add(Hash(rb.Data));
        }
        Check("다섯 상태의 해시가 서로 다름", hashes.Count == 5 && hashes.Distinct().Count() == 5);

        var shared = ResearchDataValidation.BuildFixture(C3);
        shared.Runtime.Attributes.Add(new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 7L, 0d, null));
        shared.Runtime.Attributes.Add(new EntityAttribute(2, FreeAttributeId, AttributeValueType.Text, 0L, 0d, "two"));
        V2ReadBack s = null;
        bool ok = !Throws(() => s = DirectRoundTrip(shared, "shared", out _), out var se);
        Check("같은 Attribute ID를 다른 두 Entity가 사용 → 복원 2건·해시 일치",
            ok && s.Data.Runtime.Attributes.Count(x => x.AttributeId == FreeAttributeId) == 2 && Hash(s.Data) == Hash(shared), se?.Message);
    }

    // ---------------- 변조 도구 ----------------

    /// <summary>정상 발행물을 임시 루트에 복사해 쓰기 연결로 변조하고 체크포인트 후 닫는다. 크기 단계보다 앞 단계를 보려고 Manifest 크기는 실제 값으로 맞춘다.</summary>
    static string Tamper(Set set, Action<LiteDatabase> edit)
    {
        string dir = CopyArtifact(set.Root, set.Sparse, NewRoot("tp"));
        using (var db = OpenWritable(DbIn(dir)))
        {
            edit(db);
            db.Checkpoint();
        }
        var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
        m.DataSourceSize = new FileInfo(DbIn(dir)).Length;
        File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
        return dir;
    }

    static void UpdateDoc(LiteDatabase db, string collection, BsonValue id, Action<BsonDocument> change)
    {
        var coll = db.GetCollection(collection);
        var doc = coll.FindById(id) ?? throw new InvalidOperationException($"{collection}[{id}] 없음");
        change(doc);
        if (!coll.Update(doc)) throw new InvalidOperationException($"{collection}[{id}] 갱신 실패");
    }

    /// <summary>_id를 바꾸려면 지우고 다시 넣는다.</summary>
    static void ReplaceId(LiteDatabase db, string collection, BsonValue id, BsonValue newId)
    {
        var coll = db.GetCollection(collection);
        var doc = coll.FindById(id) ?? throw new InvalidOperationException($"{collection}[{id}] 없음");
        if (!coll.Delete(id)) throw new InvalidOperationException($"{collection}[{id}] 삭제 실패");
        doc["_id"] = newId;
        coll.Insert(doc);
    }

    static void Expect(string name, V2BuildStage stage, Set set, Action<LiteDatabase> edit)
    {
        string dir;
        try { dir = Tamper(set, edit); }
        catch (Exception ex) { Check(name, false, "변조 준비 실패: " + ex.Message); return; }
        ExpectStage($"{name} → {stage}", stage, () => V2DatasetBuilder.VerifyPublished(dir, Lite, Sparse));
    }

    // ---------------- 6. 키·참조 ----------------

    static void RunKeyAndReference(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.5] 6. 키·참조 (복제본)");
        if (!sets.TryGetValue((C3, Fixed), out var c3) || !sets.TryGetValue((C2, Fixed), out var c2) || !sets.TryGetValue((C1, Fixed), out var c1))
        { Check("기준 아티팩트 존재", false); return; }
        var r = c3.Source.DataSet.Runtime;
        var a0 = r.Attributes.First(a => a.ValueType == AttributeValueType.Integer && a.AttributeId != EntityAttribute.LootTableAttributeId);
        int owner = a0.EntityId;
        string k0 = Key(a0.AttributeId);
        int e1 = r.Entities.Min(e => e.EntityId);

        // 순서가 바뀐 문서·필드는 같은 해시로 통과
        bool reordered = !Throws(() =>
        {
            string dir = Tamper(c3, db => UpdateDoc(db, Entities, owner, d =>
            {
                var items = d.ToList();
                foreach (var kv in items) d.Remove(kv.Key);
                foreach (var kv in Enumerable.Reverse(items))
                {
                    if (kv.Key == Attrs)
                    {
                        var rev = new BsonDocument();
                        foreach (var x in Enumerable.Reverse(kv.Value.AsDocument.ToList())) rev.Add(x.Key, x.Value);
                        d.Add(kv.Key, rev);
                    }
                    else d.Add(kv.Key, kv.Value);
                }
            }));
            var again = V2DatasetBuilder.VerifyPublished(dir, Lite, Sparse);
            if (again.RestoredHash != c3.Sparse.RestoredHash) throw new InvalidOperationException("해시가 달라짐");
        }, out var oe);
        Check("Entity 필드·attributes 필드 순서 역전 → 재개방 성공·같은 해시", reordered, oe?.Message);

        // 엔진 인덱스: 중복 _id·중복 장착 삽입 거부
        bool dupId = false, dupEquip = false;
        Exception de = null, qe = null;
        Tamper(c3, db =>
        {
            var coll = db.GetCollection(Entities);
            dupId = Throws(() => coll.Insert(coll.FindById(e1)), out de);
            var eqColl = db.GetCollection(LiteDbRelationalMapper.EquipmentCollection);
            var eqDoc = eqColl.FindAll().First();
            var clone = new BsonDocument();
            foreach (var kv in eqDoc) clone.Add(kv.Key, kv.Value);
            clone["_id"] = DocumentMapper.CompositeId(999999, 1);
            clone["entity_id"] = 999999;
            dupEquip = Throws(() => eqColl.Insert(clone), out qe);
        });
        Check("중복 _id 삽입 → LiteDB 거부", dupId, de?.Message);
        if (dupId) log.AppendLine("      ↳ " + Short(de.Message));
        Check("같은 Inventory instance_id 중복 장착 삽입 → uq_instance_id 거부", dupEquip, qe?.Message);
        if (dupEquip) log.AppendLine("      ↳ " + Short(qe.Message));

        // _id 타입·값
        Expect("Entity _id Int64", V2BuildStage.ReadBack, c3, db => ReplaceId(db, Entities, e1, new BsonValue((long)e1)));
        Expect("Entity _id ≠ entity_id", V2BuildStage.ReadBack, c3, db => ReplaceId(db, Entities, e1, new BsonValue(e1 + 100000)));
        var tag = c3.Source.DataSet.Master.ItemTags.First(t => t.ItemId != (int)t.TagId); // 같으면 순서를 바꿔도 _id가 같다
        int tagNo = (int)tag.TagId;
        string tagId = DocumentMapper.CompositeId(tag.ItemId, tagNo);
        Expect("복합 _id 구성 순서 뒤바뀜", V2BuildStage.ReadBack, c3, db => ReplaceId(db, "v2_item_tag", tagId, new BsonValue(DocumentMapper.CompositeId(tagNo, tag.ItemId))));
        Expect("복합 _id를 Int32로", V2BuildStage.ReadBack, c3, db => ReplaceId(db, "v2_item_tag", tagId, new BsonValue(tag.ItemId)));
        Expect("복합 키 구성 필드 Int64", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, "v2_item_tag", tagId, d => d["tag_id"] = (long)tagNo));

        // attributes 필드 자체
        Expect("attributes 누락", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d => d.Remove(Attrs)));
        Expect("attributes 명시적 null", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d => d[Attrs] = BsonValue.Null));
        Expect("attributes 배열", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d => d[Attrs] = new BsonArray()));
        Expect("attributes 대소문자 별칭 Attributes", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d =>
        {
            var v = d[Attrs];
            d.Remove(Attrs);
            d.Add("Attributes", v);
        }));
        Expect("Entity 계약 밖 필드", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d => d["extra"] = 1));
        Expect("다른 모델 문서에 attributes 필드", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, "v2_transform_state", owner, d => d[Attrs] = new BsonDocument()));

        // 속성 키 표기
        void RenameKey(string label, string newKey) => Expect($"속성 키 '{label}'", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, owner, d =>
        {
            var at = d[Attrs].AsDocument;
            var v = at[k0];
            at.Remove(k0);
            at.Add(newKey, v);
        }));
        RenameKey("A_ 대문자 접두어", "A_" + k0.Substring(2));
        RenameKey("a_ + 짧은 자리", "a_" + a0.AttributeId);
        RenameKey("a_ + 11자리", "a_0" + k0.Substring(2));
        RenameKey("a_0000000000", "a_0000000000");
        RenameKey("a_2147483648 (Int32 초과)", "a_2147483648");
        RenameKey("부호 a_+000000001", "a_+000000001");
        RenameKey("공백 a_ 000000001", "a_ 000000001");
        RenameKey("전각 숫자", "a_０" + k0.Substring(3));
        RenameKey("접두어 없음", k0.Substring(2));

        // 컬렉션·인덱스
        Expect("계약 밖 컬렉션 v2_extra", V2BuildStage.ReadBack, c3, db => db.GetCollection("v2_extra").Insert(new BsonDocument { ["_id"] = 1 }));
        Expect("v2_entity_attribute 컬렉션 추가", V2BuildStage.ReadBack, c3, db => db.GetCollection(SparseMapper.AttributeTable).Insert(new BsonDocument { ["_id"] = 1 }));
        Expect("attributes 보조 인덱스 추가", V2BuildStage.ReadBack, c3, db => db.GetCollection(Entities).EnsureIndex("ix_attr", $"$.{Attrs}.{k0}", false));
        Expect("장비 uq_instance_id 삭제", V2BuildStage.ReadBack, c3, db =>
        {
            if (!db.GetCollection(LiteDbRelationalMapper.EquipmentCollection).DropIndex(LiteDbRelationalMapper.EquipmentIndexName)) throw new InvalidOperationException("DropIndex 실패");
        });

        // Complexity·참조
        int c2e = c2.Source.DataSet.Runtime.Entities.Min(e => e.EntityId), c1e = c1.Source.DataSet.Runtime.Entities.Min(e => e.EntityId);
        Expect("C2에 동적 속성", V2BuildStage.ReadBack, c2, db => UpdateDoc(db, Entities, c2e, d => d[Attrs].AsDocument[Key(FreeAttributeId)] = 1L));
        Expect("C1에 동적 속성", V2BuildStage.ReadBack, c1, db => UpdateDoc(db, Entities, c1e, d => d[Attrs].AsDocument[Key(FreeAttributeId)] = ""));
        var inv = r.Inventory[0];
        Expect("고아 Inventory 소유자 999999", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, "v2_inventory_entry", inv.InstanceId, d => d["owner_id"] = 999999));
        var eq = r.Equipment[0];
        var foreign = r.Inventory.First(i => i.OwnerId != eq.EntityId && r.Equipment.All(x => x.InstanceId != i.InstanceId));
        Expect("다른 Entity 소유 Inventory 장착 (소유권 위반)", V2BuildStage.ReadBack, c3, db =>
        {
            var coll = db.GetCollection(LiteDbRelationalMapper.EquipmentCollection);
            var d = coll.FindOne(Query.EQ("instance_id", eq.InstanceId));
            d["instance_id"] = foreign.InstanceId;
            if (!coll.Update(d)) throw new InvalidOperationException("갱신 실패");
        });
        Expect("고아 Transform zone_id 999999", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, "v2_transform_state", owner, d => d["zone_id"] = 999999));
        var loot = r.Attributes.FirstOrDefault(a => a.AttributeId == EntityAttribute.LootTableAttributeId);
        if (loot == null) { Check("C3 예약 키 5 존재", false); return; }
        const string k5 = "a_0000000005";
        Expect("예약 키 5 → 없는 LootTable 그룹 999999", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, loot.EntityId, d => d[Attrs].AsDocument[k5] = 999999L));
        Expect("예약 키 5 → Int32", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, loot.EntityId, d => d[Attrs].AsDocument[k5] = (int)loot.IntValue));
        Expect("예약 키 5 → Double", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, loot.EntityId, d => d[Attrs].AsDocument[k5] = (double)loot.IntValue));
        Expect("예약 키 5 → String", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, Entities, loot.EntityId, d => d[Attrs].AsDocument[k5] = loot.IntValue.ToString()));
    }

    // ---------------- 7. BSON 값·헤더·Manifest 변조 ----------------

    static void RunBsonAndTamper(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.5] 7. BSON 값·헤더·Manifest 변조 (복제본)");
        if (!sets.TryGetValue((C3, Fixed), out var c3)) { Check("기준 아티팩트 존재", false); return; }
        var r = c3.Source.DataSet.Runtime;
        var a0 = r.Attributes.First(a => a.ValueType == AttributeValueType.Integer && a.AttributeId != EntityAttribute.LootTableAttributeId);
        string k0 = Key(a0.AttributeId);
        void Value(string name, BsonValue v, V2BuildStage stage = V2BuildStage.ReadBack) =>
            Expect($"속성 값 {name}", stage, c3, db => UpdateDoc(db, Entities, a0.EntityId, d => d[Attrs].AsDocument[k0] = v));
        Value("명시적 Null", BsonValue.Null);
        Value("Int32", new BsonValue(1));
        Value("Decimal", new BsonValue(1.5m));
        Value("Binary", new BsonValue(new byte[] { 1 }));
        Value("DateTime", new BsonValue(new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc)));
        Value("ObjectId", new BsonValue(ObjectId.NewObjectId()));
        Value("중첩 Document", new BsonDocument { ["v"] = 1L });
        Value("Array", new BsonArray { 1L });
        Value("Double NaN", new BsonValue(double.NaN));
        Value("Double +Infinity", new BsonValue(double.PositiveInfinity));
        Value("키·타입 유지, Int64 값 +1", new BsonValue(a0.IntValue + 1), V2BuildStage.Hash);
        Value("미예약 속성 BSON 타입 Int64 → Double (허용 타입)", new BsonValue((double)a0.IntValue), V2BuildStage.Hash);
        Value("미예약 속성 BSON 타입 Int64 → String (허용 타입)", new BsonValue(a0.IntValue.ToString()), V2BuildStage.Hash);
        Expect("기본 모델 값 변경 (level +1)", V2BuildStage.Hash, c3, db => UpdateDoc(db, Entities, a0.EntityId, d => d["level"] = d["level"].AsInt32 + 1));

        const string H = "v2_artifact_meta";
        Expect("헤더 추가 스칼라 필드", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, H, 1, d => d["extra"] = 1));
        Expect("헤더 추가 중첩 필드", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, H, 1, d => d["nested"] = new BsonDocument { ["a"] = 1 }));
        Expect("헤더 필수 필드 누락 (dataset_id)", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, H, 1, d => d.Remove("dataset_id")));
        Expect("헤더 타입 오류 (storage_schema_version String)", V2BuildStage.ReadBack, c3, db => UpdateDoc(db, H, 1, d => d["storage_schema_version"] = "1"));
        Expect("헤더 Shape Relational", V2BuildStage.Header, c3, db => UpdateDoc(db, H, 1, d => d["shape"] = "Relational"));
        Expect("헤더 storage_schema_version 2", V2BuildStage.Header, c3, db => UpdateDoc(db, H, 1, d => d["storage_schema_version"] = 2));

        void ManifestCase(string name, V2BuildStage stage, Action<DatasetManifest> edit)
        {
            string dir = CopyArtifact(c3.Root, c3.Sparse, NewRoot("mf"));
            var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            edit(m);
            File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
            ExpectStage($"{name} → {stage}", stage, () => V2DatasetBuilder.VerifyPublished(dir, Lite, Sparse));
        }
        ManifestCase("Manifest DataSeed 43", V2BuildStage.Manifest, m => m.DataSeed = 43);
        ManifestCase("Manifest Distribution WeightedV1", V2BuildStage.Manifest, m => m.DistributionProfile = Weighted.ToString());
        ManifestCase("Manifest StorageSchemaVersion 2", V2BuildStage.Manifest, m => m.StorageSchemaVersion = 2);
        ManifestCase("Manifest Format SQLite", V2BuildStage.Manifest, m => m.Format = "SQLite");
        ManifestCase("Manifest 논리 EntityAttribute +1", V2BuildStage.Counts, m => m.LogicalRecordCounts.EntityAttribute += 1);
        ManifestCase("Manifest 물리 v2_entity_state +1", V2BuildStage.Counts, m => m.PhysicalRecordCounts[Entities] += 1);
        ManifestCase("Manifest 물리에 v2_entity_attribute 키 추가", V2BuildStage.Counts, m => m.PhysicalRecordCounts[SparseMapper.AttributeTable] = 800);
        ManifestCase("Manifest DB 크기 +1", V2BuildStage.Size, m => m.DataSourceSize += 1);
    }

    static void RunDuplicateBsonKeys(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.5] 실제 파일의 중복 BSON 키");
        if (!sets.TryGetValue((C3, Fixed), out var c3)) { Check("중복 키 기준 아티팩트 존재", false); return; }
        var attr = c3.Source.DataSet.Runtime.Attributes.First(a => a.ValueType == AttributeValueType.Integer && a.AttributeId != EntityAttribute.LootTableAttributeId);
        string key = Key(attr.AttributeId);
        string marker = Key(int.MaxValue);
        int expectedCount = c3.Source.DataSet.Runtime.Attributes.Count(a => a.EntityId == attr.EntityId);

        foreach (string duplicate in new[] { key, key.ToUpperInvariant() })
        {
            // 같은 값의 두 번째 필드를 만든 뒤 임시 복제본에서 이름 바이트만 바꾼다.
            string dir = Tamper(c3, db => UpdateDoc(db, Entities, attr.EntityId, d => d[Attrs].AsDocument.Add(marker, new BsonValue(attr.IntValue))));
            string path = DbIn(dir);
            var bytes = File.ReadAllBytes(path);
            var from = Encoding.UTF8.GetBytes(marker + "\0");
            var to = Encoding.UTF8.GetBytes(duplicate + "\0");
            int offset = bytes.AsSpan().IndexOf(from);
            if (offset < 0 || bytes.AsSpan(offset + from.Length).IndexOf(from) >= 0 || from.Length != to.Length)
            {
                Check($"'{duplicate}' 중복 BSON fixture 준비", false);
                continue;
            }
            to.CopyTo(bytes, offset);
            File.WriteAllBytes(path, bytes);

            using (var db = OpenReadOnly(path))
            {
                var decoded = db.GetCollection(Entities).FindById(attr.EntityId)[Attrs].AsDocument;
                Check($"'{duplicate}' 중복이 LiteDB 역직렬화에서 합쳐짐을 확인",
                    decoded.Count == expectedCount && decoded[key].Type == BsonType.Int64 && decoded[key].AsInt64 == attr.IntValue);
            }
            bool refused = Throws(() => V2DatasetBuilder.VerifyPublished(dir, Lite, Sparse), out var error);
            Check($"'{duplicate}' 중복 BSON 파일 재개방 → ReadBack",
                refused && error is V2ArtifactException artifact && artifact.Stage == V2BuildStage.ReadBack &&
                artifact.Message.Contains($"중복 BSON 필드 '{duplicate}'"), error?.Message ?? "예외 없음");
        }
    }

    // ---------------- 8. 발행 보호 ----------------

    static void RunPublish(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.5] 8. 발행 보호 (실패·취소·충돌)");
        if (!sets.TryGetValue((C3, Fixed), out var c3)) { Check("기준 아티팩트 존재", false); return; }
        var src = c3.Source;
        var spec = c3.Spec;
        string ScaleDir(string root) => Path.Combine(root, V2DatasetPath.RootFolderName, "LiteDB", "Sparse", "S100");
        bool Clean(string root) => !Directory.Exists(ScaleDir(root)) || Directory.GetFileSystemEntries(ScaleDir(root)).Length == 0;
        {
            string root = NewRoot("wf");
            int calls = 0;
            ExpectStage("쓰기 도중 실패 → Write", V2BuildStage.Write, () => V2DatasetBuilder.Build(src, spec, Lite, Sparse, root,
                onStage: s => { if (s == V2BuildStage.Write && ++calls == 3) throw new IOException("주입된 쓰기 실패"); }));
            Check("쓰기 실패 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cw");
            int calls = 0;
            using (var cts = new CancellationTokenSource())
                ExpectStage("쓰기 도중 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Lite, Sparse, root, cts.Token,
                    s => { if (s == V2BuildStage.Write && ++calls == 2) cts.Cancel(); }));
            Check("쓰기 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cm");
            using (var cts = new CancellationTokenSource())
                ExpectStage("발행 직전 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Lite, Sparse, root, cts.Token,
                    s => { if (s == V2BuildStage.Publish) cts.Cancel(); }));
            Check("발행 직전 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string existing = c3.Sparse.Directory;
            var before = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            ExpectStage("기존 결과물 목적지 재빌드 → Conflict", V2BuildStage.Conflict, () => V2DatasetBuilder.Build(src, spec, Lite, Sparse, c3.Root));
            var after = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            Check("충돌 후 기존 DB·Manifest SHA-256 보존·staging 없음·재검증",
                before.Count == 2 && before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
                Directory.GetFileSystemEntries(Path.GetDirectoryName(existing)).All(p => !Path.GetFileName(p).StartsWith(V2DatasetPath.StagingPrefix)) &&
                !Throws(() => V2DatasetBuilder.VerifyPublished(existing, Lite, Sparse), out _));
        }
        Check("모든 LiteDB Sparse 발행 디렉터리에 DB·Manifest 두 파일만 (체크포인트 로그 없음)",
            sets.Values.All(s => Directory.GetFileSystemEntries(s.Sparse.Directory).Length == 2));
    }
}
