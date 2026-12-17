using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// Phase 3.2 LiteDB × Relational 검증. 시스템 임시 폴더 아래 자체 루트만 사용하고 끝나면 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase32Validation.RunPhase32 -logFile <log>
/// </summary>
public static class ResearchDataPhase32Validation
{
    const string ExpectedHashS100C2Fixed = "43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc";
    const string ExpectedHashS100C3Fixed = "8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd";
    const ulong ExpectedRandomStateSeed42 = 0xD0B9BC28F45715F1UL;

    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const V2StorageFormat Sql = V2StorageFormat.SQLite, Lite = V2StorageFormat.LiteDB;
    const DataShape Doc = DataShape.Document, Rel = DataShape.Relational;

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string tempRoot;

    public static void RunPhase32()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME32_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3.2] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunSupport();
            var sets = RunMatrix();
            RunFileAccess(sets);
            RunFixtures();
            RunKeyAndType(sets);
            RunReferenceHashManifest(sets);
            RunPublish(sets);
            log.AppendLine($"[Phase3.2] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.2] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3.2] 임시 폴더 정리 실패: " + ex.Message); }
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

    /// <summary>기대 단계와, 주어진 경우 진단 문자열 포함 여부를 확인한다.</summary>
    static void ExpectStage(string name, V2BuildStage expected, Action action, string mustContain = null)
    {
        try
        {
            action();
            Check(name, false, "예외 없음");
        }
        catch (V2ArtifactException ex)
        {
            bool ok = ex.Stage == expected && (mustContain == null || ex.Message.Contains(mustContain));
            Check(name, ok, $"Stage {ex.Stage}: {ex.Message}");
            if (ok) log.AppendLine("      ↳ " + Short(ex.Message.Replace('\n', ' ')));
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

    static LiteDatabase OpenWritable(string path) => new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct });
    static LiteDatabase OpenReadOnly(string path) => new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct, ReadOnly = true });

    static V2ArtifactHeader DummyHeader(CanonicalDataSet ds) => new V2ArtifactHeader
    {
        DatasetId = "v2-" + new string('0', 64),
        CanonicalStateHash = new string('0', 64),
        SchemaVersion = CanonicalDataSet.SchemaVersion,
        GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
        HashFormatVersion = CanonicalStateHash.FormatVersion,
        StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
        Complexity = ds.Complexity.ToString(),
        Shape = Rel.ToString(),
        Format = Lite.ToString(),
    };

    /// <summary>소규모 fixture: Builder로 직접 쓰고 닫은 뒤 새 읽기 전용 연결로 읽는다.</summary>
    static V2ReadBack DirectRoundTrip(CanonicalDataSet ds, string label, out string path)
    {
        path = Path.Combine(NewRoot("rt"), label + ".db");
        var b = new LiteDbRelationalV2FormatBuilder();
        b.Write(ds, DummyHeader(ds), path, CancellationToken.None, null);
        return b.Read(path);
    }

    static string CountsJson(LogicalRecordCounts c) => JsonConvert.SerializeObject(c);

    sealed class Set
    {
        public string Root;
        public CanonicalGenerationResult Source;
        public CanonicalDataSpec Spec;
        public V2Artifact LiteRel, SqlRel, SqlDoc, LiteDoc;
    }

    // ---------------- 1. 지원 조합·Editor ----------------

    static void RunSupport()
    {
        log.AppendLine("[Phase3.2] 1. 지원 조합·Editor 선택");
        Check("지원 조합 4개 (SQLite/LiteDB × Relational/Document)",
            V2DatasetBuilder.IsSupported(Lite, Rel) && V2DatasetBuilder.IsSupported(Lite, Doc) && V2DatasetBuilder.IsSupported(Sql, Rel) && V2DatasetBuilder.IsSupported(Sql, Doc));
        Check("SQLite × Sparse 지원 (Phase 3.4)", V2DatasetBuilder.IsSupported(Sql, DataShape.Sparse));
        var res = CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1));
        foreach (var f in new[] { Lite })
        {
            string root = NewRoot("unsup");
            Check($"{f} × Sparse Unsupported", !V2DatasetBuilder.IsSupported(f, DataShape.Sparse));
            ExpectStage($"{f} × Sparse 빌드 → Unsupported (쓰기 전)", V2BuildStage.Unsupported, () => V2DatasetBuilder.Build(res, Spec(DataScale.S100, C1), f, DataShape.Sparse, root));
            Check($"{f} × Sparse 출력 없음", !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName)));
        }

        var picked = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Relational);
        Check("Editor: LiteDB + Relational → (LiteDB, Relational) 한 조합", picked.Length == 1 && picked[0] == (Lite, Rel), string.Join(", ", picked));
        Check("Editor: 기존 세 조합 각각 선택 유지",
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Relational).SequenceEqual(new[] { (Sql, Rel) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Document).SequenceEqual(new[] { (Sql, Doc) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Document).SequenceEqual(new[] { (Lite, Doc) }));
        Check("Editor: 전체 선택 → 5개 (Phase 3.4), LiteDB 전체 → 2개",
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All).Length == 5 &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.All).Length == 2);
    }

    // ---------------- 2. S100 매트릭스 ----------------

    static Dictionary<(DataComplexity, DistributionProfile), Set> RunMatrix()
    {
        log.AppendLine("[Phase3.2] 2. S100 매트릭스 (Canonical 6 → 지원 조합 4개)");
        var sets = new Dictionary<(DataComplexity, DistributionProfile), Set>();
        var expectedTotals = new Dictionary<(DataComplexity, DistributionProfile), long>
        {
            [(C1, Fixed)] = 5802, [(C1, Weighted)] = 5802, [(C2, Fixed)] = 15402,
            [(C2, Weighted)] = 15259, [(C3, Fixed)] = 23652, [(C3, Weighted)] = 23509,
        };
        string root = NewRoot("mx");

        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            string tag = $"S100/{c}/{d}";
            var spec = Spec(DataScale.S100, c, d);
            var res = CanonicalDataGenerator.Generate(spec); // 논리 요청당 한 번 생성해 네 조합에 전달
            string logicalBefore = res.Manifest.ToJson();
            var set = new Set { Root = root, Source = res, Spec = spec };
            try
            {
                set.LiteRel = V2DatasetBuilder.Build(res, spec, Lite, Rel, root);
                set.SqlRel = V2DatasetBuilder.Build(res, spec, Sql, Rel, root);
                set.SqlDoc = V2DatasetBuilder.Build(res, spec, Sql, Doc, root);
                set.LiteDoc = V2DatasetBuilder.Build(res, spec, Lite, Doc, root);
            }
            catch (Exception ex) { Check($"{tag} 네 조합 빌드·검증", false, ex.Message); continue; }
            sets[(c, d)] = set;

            // 최종 경로를 새 읽기 전용 연결로 다시 열어 네 조합을 대조한다.
            V2Artifact[] all = null;
            bool reopened = !Throws(() => all = new[]
            {
                V2DatasetBuilder.VerifyPublished(set.LiteRel.Directory, Lite, Rel),
                V2DatasetBuilder.VerifyPublished(set.SqlRel.Directory, Sql, Rel),
                V2DatasetBuilder.VerifyPublished(set.SqlDoc.Directory, Sql, Doc),
                V2DatasetBuilder.VerifyPublished(set.LiteDoc.Directory, Lite, Doc),
            }, out var err);
            Check($"{tag} 네 조합 최종 경로 재개방 검증", reopened, err?.Message);
            if (!reopened) continue;

            var a = all[0];
            var m = a.Manifest;
            var lc = res.Manifest.LogicalRecordCounts;
            long physical = m.PhysicalRecordCounts.Values.Sum();
            string original = res.Manifest.CanonicalStateHash;
            Check($"{tag} 재개방 해시: 원본 = 네 조합", all.All(x => x.RestoredHash == original), string.Join("/", all.Select(x => x.RestoredHash.Substring(0, 8))));
            Check($"{tag} DatasetId 네 조합 동일", all.All(x => x.Manifest.DatasetId == res.Manifest.DatasetId));
            string expectedCounts = CountsJson(lc);
            Check($"{tag} 복원 논리 건수 네 조합 동일", all.All(x => CountsJson(CanonicalDataGenerator.CountRecords(x.Restored)) == expectedCounts && CountsJson(x.Manifest.LogicalRecordCounts) == expectedCounts));
            var sqlPhysical = all[1].Manifest.PhysicalRecordCounts;
            Check($"{tag} 모델별 물리 건수 = SQLite Relational (24개 항목)",
                m.PhysicalRecordCounts.Count == 24 && sqlPhysical.Count == 24 && m.PhysicalRecordCounts.All(kv => sqlPhysical.TryGetValue(kv.Key, out var v) && v == kv.Value));
            Check($"{tag} 물리 합계 = MasterTotal + RuntimeTotal + 1 = {expectedTotals[(c, d)]}",
                physical == lc.MasterTotal + lc.RuntimeTotal + 1 && physical == expectedTotals[(c, d)], $"{physical}");
            Check($"{tag} Manifest LiteDB/Relational/StorageSchemaVersion 1", m.Format == "LiteDB" && m.Shape == "Relational" && m.StorageSchemaVersion == 1);
            Check($"{tag} DataSourceSize = DB 바이트, 파일 2개 (로그 없음)", m.DataSourceSize == new FileInfo(a.DbPath).Length && Directory.GetFileSystemEntries(a.Directory).Length == 2);
            Check($"{tag} 경로 V2/LiteDB/Relational/S100/<DatasetId>",
                a.Directory.EndsWith(Path.Combine("V2", "LiteDB", "Relational", "S100", m.DatasetId)) && Path.GetFileName(a.DbPath) == $"GameData_V2_S100_{c}_Relational.db");
            Check($"{tag} 원본 논리 Manifest 불변 (물리 필드 없음)",
                res.Manifest.ToJson() == logicalBefore && res.Manifest.Shape == null && res.Manifest.PhysicalRecordCounts == null &&
                res.Manifest.DataSourceSize == null && res.Manifest.StorageSchemaVersion == null);
            Check($"{tag} 복원 RandomState 상위 비트 보존", a.Restored.Runtime.World.RandomState == ExpectedRandomStateSeed42);
            if (d == Fixed && c != C1)
                Check($"{tag} §16.3 기준 해시", a.RestoredHash == (c == C2 ? ExpectedHashS100C2Fixed : ExpectedHashS100C3Fixed), a.RestoredHash);
            log.AppendLine($"    {tag}/LiteDB×Relational: Id {m.DatasetId}, 해시 {a.RestoredHash}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal}, 물리 {physical}, 크기 {m.DataSourceSize:N0} B " +
                           $"(SQLite Rel {all[1].Manifest.DataSourceSize:N0}, SQLite Doc {all[2].Manifest.DataSourceSize:N0}, LiteDB Doc {all[3].Manifest.DataSourceSize:N0})");
        }
        if (sets.TryGetValue((C1, Fixed), out var f1) && sets.TryGetValue((C1, Weighted), out var w1))
            Check("C1 Fixed/Weighted: 해시 같고 DatasetId·경로 다름",
                f1.LiteRel.RestoredHash == w1.LiteRel.RestoredHash && f1.LiteRel.Manifest.DatasetId != w1.LiteRel.Manifest.DatasetId && f1.LiteRel.Directory != w1.LiteRel.Directory);
        Check("LiteDB Relational 6개 묶음 발행", sets.Count == 6 && sets.Values.Select(s => s.LiteRel.Directory).Distinct().Count() == 6);
        return sets;
    }

    // ---------------- 3. 실제 파일 키 접근 ----------------

    static void RunFileAccess(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.2] 3. 최종 파일 키 접근 (읽기 전용 Direct)");
        if (!sets.TryGetValue((C3, Fixed), out var set)) { Check("S100/C3 LiteDB Relational 존재", false); return; }
        var r = set.Source.DataSet.Runtime;
        var eq = r.Equipment[0];
        var entity = r.Entities.Single(e => e.EntityId == eq.EntityId);
        var skill = r.Skills[0];
        var rel = r.Relations[0];

        using (var db = OpenReadOnly(set.LiteRel.DbPath))
        {
            var e = db.GetCollection("v2_entity_state").FindById(entity.EntityId);
            Check("FindById(Int32): Entity HP·is_alive Boolean",
                e != null && e["_id"].IsInt32 && e["entity_id"].AsInt32 == entity.EntityId && e["current_hp"].AsInt32 == entity.CurrentHp &&
                e["is_alive"].IsBoolean && e["is_alive"].AsBoolean == entity.IsAlive);
            var s = db.GetCollection("v2_skill_state").FindById(DocumentMapper.CompositeId(skill.EntityId, skill.SkillId));
            Check("FindById(String 20자리): SkillState 복합 키 행", s != null && s["_id"].AsString.Length == 20 && s["remaining_cooldown"].AsInt32 == skill.RemainingCooldown);
            var rd = db.GetCollection("v2_entity_relation").FindById(DocumentMapper.CompositeId(rel.SourceId, rel.TargetId, (int)rel.RelationType));
            Check("FindById(String 30자리): EntityRelation 세 구성 요소", rd != null && rd["_id"].AsString.Length == 30 && rd["source_id"].AsInt32 == rel.SourceId && rd["target_id"].AsInt32 == rel.TargetId);

            var inventory = db.GetCollection("v2_inventory_entry").Find(Query.EQ("owner_id", eq.EntityId)).ToList();
            var equipment = db.GetCollection("v2_equipment_state").Find(Query.EQ("entity_id", eq.EntityId)).ToList();
            var owned = new HashSet<int>(inventory.Select(x => x["instance_id"].AsInt32));
            Check("참조 키 조회: Entity의 Inventory 수 = Canonical", inventory.Count == r.Inventory.Count(x => x.OwnerId == eq.EntityId));
            Check("참조 키 조회: Entity의 Equipment instance_id ⊆ 소유 Inventory",
                equipment.Count == r.Equipment.Count(x => x.EntityId == eq.EntityId) && equipment.All(x => owned.Contains(x["instance_id"].AsInt32)));

            var world = db.GetCollection(DocumentMapper.WorldCollection).FindById(1);
            Check("WorldState _id 1·current_tick Int64·random_state 8바이트 LE",
                world != null && world["id"].AsInt32 == 1 && world["current_tick"].IsInt64 && world["random_state"].AsBinary.Length == 8 &&
                System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(world["random_state"].AsBinary) == ExpectedRandomStateSeed42);

            var indexes = db.GetCollection("$indexes").FindAll().Where(ix => ix["collection"].AsString == LiteDbRelationalMapper.EquipmentCollection).ToList();
            log.AppendLine("    $indexes(v2_equipment_state): " + string.Join("; ", indexes.Select(ix => $"{ix["name"]} {ix["expression"]} unique={ix["unique"]}")));
            Check("$indexes: 장비 _id·uq_instance_id($.instance_id) 유니크", indexes.Count == 2 &&
                indexes.Any(ix => ix["name"].AsString == "uq_instance_id" && ix["expression"].AsString == "$.instance_id" && ix["unique"].AsBoolean));
        }
        Check("키 접근 후 부가 파일 없음·재검증 통과", !Throws(() => V2DatasetBuilder.VerifyPublished(set.LiteRel.Directory, Lite, Rel), out var err), err?.Message);
    }

    // ---------------- 4. 수동 fixture ----------------

    static void RunFixtures()
    {
        log.AppendLine("[Phase3.2] 4. 수동 fixture (Builder 직접 쓰기·닫기·읽기)");
        foreach (var c in new[] { C1, C2, C3 })
        {
            var ds = ResearchDataValidation.BuildFixture(c);
            V2ReadBack rb = null;
            bool ok = !Throws(() => rb = DirectRoundTrip(ds, $"p1_{c}", out _), out var err);
            Check($"Phase 1 fixture {c} 왕복 해시·검증", ok && CanonicalStateHash.Compute(rb.Data) == CanonicalStateHash.Compute(ds) && CanonicalStateValidator.Validate(rb.Data).Count == 0, err?.Message);
        }

        var src = ResearchDataPhase3Validation.BoundaryFixture();
        var at = src.Runtime.Attributes;
        at.Add(new EntityAttribute(1000, 14, AttributeValueType.Text, 0L, 0d, "2026-12-17T09:00:00+09:00"));
        at.Add(new EntityAttribute(1000, 15, AttributeValueType.Text, 0L, 0d, @"literal A \n escape"));
        at.Add(new EntityAttribute(1000, 16, AttributeValueType.Integer, 0L, 0d, null));
        at.Add(new EntityAttribute(1000, 17, AttributeValueType.Boolean, 0L, 0d, null));
        at.Add(new EntityAttribute(1000, 18, AttributeValueType.Text, 0L, 0d, "null"));
        at.Add(new EntityAttribute(1000, 19, AttributeValueType.Real, 0L, double.Epsilon, null));
        at.Add(new EntityAttribute(1000, 20, AttributeValueType.Real, 0L, 0.1, null));
        var issues = CanonicalStateValidator.Validate(src);
        Check("경계 fixture 자체 유효", issues.Count == 0, string.Join("; ", issues.Take(5)));

        V2ReadBack back = null;
        string path = null;
        if (Throws(() => back = DirectRoundTrip(src, "boundary", out path), out var e)) { Check("경계 fixture 왕복", false, e.Message); return; }
        var d = back.Data;
        var w = d.Runtime.World;
        EntityAttribute A(int entity, int key) => d.Runtime.Attributes.FirstOrDefault(a => a.EntityId == entity && a.AttributeId == key);

        Check("경계 왕복 해시 일치·검증 이슈 없음", CanonicalStateHash.Compute(d) == CanonicalStateHash.Compute(src) && CanonicalStateValidator.Validate(d).Count == 0);
        Check("WorldState: Tick 5e9·다음 ID 1001/1001·PRNG 0x8000000000000001",
            w.CurrentTick == 5_000_000_000L && w.NextEntityId == 1001 && w.NextInventoryInstanceId == 1001 && w.RandomState == 0x8000_0000_0000_0001UL);
        Check("Int64: Min·Max·-1·3e9·0",
            A(1000, 6)?.IntValue == long.MinValue && A(1000, 7)?.IntValue == long.MaxValue && A(1000, 13)?.IntValue == -1L && A(1, 1)?.IntValue == 3_000_000_000L && A(1000, 16)?.IntValue == 0L);
        Check("실수: -1.5e300·0.125·0.1·Epsilon 정확", A(1000, 12)?.RealValue == -1.5e300 && A(1, 2)?.RealValue == 0.125 && A(1000, 20)?.RealValue == 0.1 && A(1000, 19)?.RealValue == double.Epsilon);
        Check("Single 좌표 정확 복원", d.Runtime.Transforms.Single(t => t.EntityId == 1000) is var t1 && t1.PosX == 123.456f && t1.PosY == -0.0625f && t1.PosZ == 1e-7f);
        Check("false·0·null: 사망 Entity, Boolean 속성 0, null 텍스트",
            d.Runtime.Entities.Single(x => x.EntityId == 2) is var e2 && !e2.IsAlive && A(1000, 17)?.IntValue == 0 && A(1000, 17)?.ValueType == AttributeValueType.Boolean && A(1, 1)?.TextValue == null);
        Check("문자열: 빈 문자열·공백·앞뒤 공백·다국어·\"null\"·날짜 모양·이스케이프 표기",
            A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞" &&
            A(1000, 18)?.TextValue == "null" && A(1000, 14)?.TextValue == "2026-12-17T09:00:00+09:00" && A(1000, 15)?.TextValue == @"literal A \n escape");
        Check("비연속 Entity {1, 2, 1000}·Inventory {101, 102, 103, 1000}과 소유자",
            d.Runtime.Entities.Select(x => x.EntityId).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 1000 }) &&
            d.Runtime.Inventory.Select(x => x.InstanceId).OrderBy(x => x).SequenceEqual(new[] { 101, 102, 103, 1000 }) &&
            d.Runtime.Inventory.Single(x => x.InstanceId == 1000).OwnerId == 1000);

        using (var db = OpenReadOnly(path))
        {
            var attrs = db.GetCollection("v2_entity_attribute");
            var a16 = attrs.FindById(DocumentMapper.CompositeId(1000, 16));
            var a14 = attrs.FindById(DocumentMapper.CompositeId(1000, 14));
            var a6 = attrs.FindById(DocumentMapper.CompositeId(1000, 6));
            Check("BSON 타입: int_value 0도 Int64, real_value Double, text_value Null",
                a16 != null && a16["int_value"].Type == BsonType.Int64 && a16["real_value"].Type == BsonType.Double && a16["text_value"].Type == BsonType.Null);
            Check("BSON 타입: 날짜 모양 문자열은 String, Int64 Min 그대로", a14?["text_value"].Type == BsonType.String && a6?["int_value"].AsInt64 == long.MinValue);
            var e2doc = db.GetCollection("v2_entity_state").FindById(2);
            var world = db.GetCollection(DocumentMapper.WorldCollection).FindById(1);
            Check("BSON 타입: is_alive false Boolean, current_tick Int64 5e9",
                e2doc?["is_alive"].Type == BsonType.Boolean && !e2doc["is_alive"].AsBoolean && world?["current_tick"].Type == BsonType.Int64 && world["current_tick"].AsInt64 == 5_000_000_000L);
        }

        // 표현할 수 없는 입력은 파일을 만들기 전에 거부한다.
        var bad = ResearchDataValidation.BuildFixture(C3);
        bad.Runtime.Attributes.Add(new EntityAttribute(1, 99, AttributeValueType.Text, 0L, 0d, "a\uD800b"));
        string badPath = Path.Combine(NewRoot("bad"), "surrogate.db");
        Check("고립 surrogate 텍스트 → 쓰기 전 거부, 파일 없음",
            Throws(() => new LiteDbRelationalV2FormatBuilder().Write(bad, DummyHeader(bad), badPath, CancellationToken.None, null), out var se) &&
            se.Message.Contains("surrogate") && !File.Exists(badPath), se?.Message);

        // Builder는 참조를 강제하지 않는다. 직접 쓰기·읽기 경계에서도 검증기가 고아 행을 진단해야 한다.
        var orphan = ResearchDataValidation.BuildFixture(C2);
        orphan.Runtime.Inventory.Add(new InventoryEntry(104, 99, 501, 1, 100));
        V2ReadBack orb = null;
        bool wrote = !Throws(() => orb = DirectRoundTrip(orphan, "orphan", out _), out var oe);
        var orphanIssues = wrote ? CanonicalStateValidator.Validate(orb.Data) : new List<ValidationIssue>();
        Check("고아 Inventory 행 직접 왕복 → 검증기 MissingReference 진단", wrote && orphanIssues.Any(i => i.Rule == ValidationRule.MissingReference && i.Kind == nameof(InventoryEntry)),
            wrote ? string.Join("; ", orphanIssues.Take(3)) : oe.Message);
    }

    // ---------------- 5. 키·타입·인덱스 ----------------

    /// <summary>복제본을 쓰기 연결로 열어 변조하고 체크포인트 후 닫는다.</summary>
    static string Tamper(Set set, Action<LiteDatabase> edit)
    {
        string dir = CopyArtifact(set.Root, set.LiteRel, NewRoot("tp"));
        using (var db = OpenWritable(DbIn(dir)))
        {
            edit(db);
            db.Checkpoint();
        }
        return dir;
    }

    static void UpdateDoc(LiteDatabase db, string collection, BsonValue id, Action<BsonDocument> change)
    {
        var coll = db.GetCollection(collection);
        var doc = coll.FindById(id) ?? throw new InvalidOperationException($"{collection}[{id}] 없음");
        change(doc);
        if (!coll.Update(doc)) throw new InvalidOperationException($"{collection}[{id}] 갱신 실패");
    }

    static void RunKeyAndType(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.2] 5. 키·타입·인덱스 (S100/C3 FixedV1 복제본: Equipment·Skill 포함)");
        if (!sets.TryGetValue((C3, Fixed), out var c2)) { Check("S100/C3 아티팩트 존재", false); return; }
        var r = c2.Source.DataSet.Runtime;
        int e1 = r.Entities.Min(e => e.EntityId);
        var skill = r.Skills[0];
        string skillId = DocumentMapper.CompositeId(skill.EntityId, skill.SkillId);
        var eq = r.Equipment[0];

        // 임시 복제본 컬렉션에 직접 삽입: 엔진 수준 키·유니크 인덱스 거부
        {
            string dir = CopyArtifact(c2.Root, c2.LiteRel, NewRoot("dup"));
            using (var db = OpenWritable(DbIn(dir)))
            {
                var entities = db.GetCollection("v2_entity_state");
                var dupEntity = entities.FindById(e1);
                Check("단일 _id 중복 Insert 거부", Throws(() => entities.Insert(dupEntity), out var x1), x1?.Message);
                log.AppendLine("      ↳ " + Short(x1?.Message));
                var skills = db.GetCollection("v2_skill_state");
                var dupSkill = skills.FindById(skillId);
                Check("복합 _id 중복 Insert 거부", Throws(() => skills.Insert(dupSkill), out var x2), x2?.Message);
                var equipment = db.GetCollection(LiteDbRelationalMapper.EquipmentCollection);
                var other = equipment.FindById(DocumentMapper.CompositeId(eq.EntityId, (int)eq.SlotType));
                other["_id"] = DocumentMapper.CompositeId(999_999, (int)eq.SlotType);
                other["entity_id"] = 999_999;
                Check("다른 장비 _id에 같은 instance_id Insert → uq_instance_id 거부",
                    Throws(() => equipment.Insert(other), out var x3) && x3.Message.Contains(LiteDbRelationalMapper.EquipmentIndexName), x3?.Message);
                log.AppendLine("      ↳ " + Short(x3?.Message));
                Check("거부 후 건수 불변", entities.Count() == r.Entities.Count && equipment.Count() == r.Equipment.Count);
            }
        }

        void Expect(string name, V2BuildStage stage, Action<LiteDatabase> edit, string mustContain = null)
        {
            string dir;
            try { dir = Tamper(c2, edit); }
            catch (Exception ex) { Check(name, false, "변조 준비 실패: " + ex.Message); return; }
            ExpectStage(name, stage, () => V2DatasetBuilder.VerifyPublished(dir, Lite, Rel), mustContain);
        }

        Expect("유효 문서 유지 + uq_instance_id 삭제 → ReadBack", V2BuildStage.ReadBack,
            db => { if (!db.GetCollection(LiteDbRelationalMapper.EquipmentCollection).DropIndex(LiteDbRelationalMapper.EquipmentIndexName)) throw new InvalidOperationException("DropIndex 실패"); },
            LiteDbRelationalMapper.EquipmentIndexName);
        Expect("계약에 없는 보조 인덱스 추가 → ReadBack", V2BuildStage.ReadBack,
            db => db.GetCollection("v2_entity_state").EnsureIndex("ix_level", "$.level", false), "ix_level");
        Expect("단일 키 필드 ≠ _id (entity_id 변경) → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["entity_id"] = 999_999), "_id");
        Expect("복합 키 구성 필드 ≠ _id (skill_id 변경) → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, "v2_skill_state", skillId, doc => doc["skill_id"] = skill.SkillId + 1), "_id");
        Expect("형식이 같은 다른 복합 _id → ReadBack", V2BuildStage.ReadBack, db =>
        {
            var coll = db.GetCollection("v2_skill_state");
            var doc = coll.FindById(skillId);
            coll.Delete(skillId);
            doc["_id"] = DocumentMapper.CompositeId(skill.EntityId, 999_999);
            coll.Insert(doc);
        }, "_id");
        Expect("Int32 키 _id를 Int64로 → ReadBack", V2BuildStage.ReadBack, db =>
        {
            var coll = db.GetCollection("v2_entity_state");
            var doc = coll.FindById(e1);
            coll.Delete(e1);
            doc["_id"] = new BsonValue((long)e1);
            coll.Insert(doc);
        }, "_id");
        Expect("Int32 → Int64 필드 (level) → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["level"] = new BsonValue((long)doc["level"].AsInt32)), "Int64");
        Expect("Int64 → Int32 필드 (current_tick) → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, DocumentMapper.WorldCollection, 1, doc => doc["current_tick"] = new BsonValue((int)doc["current_tick"].AsInt64)), "Int32");
        Expect("Boolean → Int32 (is_alive 1) → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["is_alive"] = 1), "Bool");
        Expect("필수 필드 누락 (level) → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, "v2_entity_state", e1, doc => doc.Remove("level")), "누락");
        Expect("계약에 없는 필드 추가 → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["extra"] = 1), "extra");
        Expect("중첩 문서 필드 (level = { }) → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["level"] = new BsonDocument { ["v"] = 1 }), "Document");
        Expect("헤더 추가 스칼라 필드 → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, DocumentMapper.ArtifactMetaCollection, 1, doc => doc["extra_scalar"] = 1),
            "v2_artifact_meta: 계약에 없는 필드 [extra_scalar]");
        Expect("헤더 추가 중첩 문서 → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, DocumentMapper.ArtifactMetaCollection, 1, doc => doc["extra_document"] = new BsonDocument { ["v"] = 1 }),
            "v2_artifact_meta: 계약에 없는 필드 [extra_document]");
        Expect("헤더 format 중첩 문서 치환 → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, DocumentMapper.ArtifactMetaCollection, 1, doc => doc["format"] = new BsonDocument { ["v"] = "LiteDB" }),
            "v2_artifact_meta.format: String이 아님 (Document)");
        Expect("헤더 storage_schema_version 배열 치환 → ReadBack", V2BuildStage.ReadBack,
            db => UpdateDoc(db, DocumentMapper.ArtifactMetaCollection, 1, doc => doc["storage_schema_version"] = new BsonArray { 1 }),
            "v2_artifact_meta.storage_schema_version: Int32이 아님 (Array)");
        Expect("random_state 2바이트 → ReadBack", V2BuildStage.ReadBack, db => UpdateDoc(db, DocumentMapper.WorldCollection, 1, doc => doc["random_state"] = new BsonValue(new byte[] { 1, 2 })), "길이 2");
        Expect("허용 목록 밖 컬렉션 → ReadBack", V2BuildStage.ReadBack, db => db.GetCollection("v2_extra").Insert(new BsonDocument { ["_id"] = 1 }), "v2_extra");
        Expect("WorldState 두 번째 문서 → ReadBack", V2BuildStage.ReadBack, db =>
        {
            var coll = db.GetCollection(DocumentMapper.WorldCollection);
            var doc = coll.FindById(1);
            doc["_id"] = 2;
            doc["id"] = 2;
            coll.Insert(doc);
        });
        Expect("활성 컬렉션 삭제 (v2_skill_state) → Counts", V2BuildStage.Counts, db => db.DropCollection("v2_skill_state"), "SkillState: 기대 600, 실제 0");
    }

    // ---------------- 6. 참조·해시·Manifest ----------------

    static void RunReferenceHashManifest(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.2] 6. 참조·해시·Manifest (S100/C3 FixedV1 복제본)");
        if (!sets.TryGetValue((C3, Fixed), out var c2)) { Check("S100/C3 아티팩트 존재", false); return; }
        var r = c2.Source.DataSet.Runtime;
        int e1 = r.Entities.Min(e => e.EntityId);
        var eq = r.Equipment[0];
        int otherOwner = r.Entities.First(e => e.EntityId != eq.EntityId).EntityId;

        void Expect(string name, V2BuildStage stage, Action<LiteDatabase> edit, string mustContain = null)
        {
            string dir = Tamper(c2, edit);
            ExpectStage(name, stage, () => V2DatasetBuilder.VerifyPublished(dir, Lite, Rel), mustContain);
        }
        Expect("Entity 정의 고아 참조 (definition_id 999999) → Validation/MissingReference", V2BuildStage.Validation,
            db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["definition_id"] = 999_999), "MissingReference");
        Expect("장착 Inventory 소유자를 다른 Entity로 → Validation/EquipmentOwner", V2BuildStage.Validation,
            db => UpdateDoc(db, "v2_inventory_entry", eq.InstanceId, doc => doc["owner_id"] = otherOwner), "EquipmentOwner");
        Expect("관계 대상 고아 (target_id 999999, _id 재계산) → Validation/MissingReference", V2BuildStage.Validation, db =>
        {
            var rel = r.Relations[0];
            var coll = db.GetCollection("v2_entity_relation");
            string id = DocumentMapper.CompositeId(rel.SourceId, rel.TargetId, (int)rel.RelationType);
            var doc = coll.FindById(id);
            coll.Delete(id);
            doc["target_id"] = 999_999;
            doc["_id"] = DocumentMapper.CompositeId(rel.SourceId, 999_999, (int)rel.RelationType);
            coll.Insert(doc);
        }, "MissingReference");
        Expect("WorldState next_entity_id = 최댓값 이하 → Validation", V2BuildStage.Validation,
            db => UpdateDoc(db, DocumentMapper.WorldCollection, 1, doc => doc["next_entity_id"] = r.Entities.Max(x => x.EntityId)));
        Expect("타입·참조·건수 유지한 값 변경 (attack +1) → Hash", V2BuildStage.Hash,
            db => UpdateDoc(db, "v2_entity_state", e1, doc => doc["attack"] = doc["attack"].AsInt32 + 1));

        void ManifestCase(string name, V2BuildStage stage, Action<DatasetManifest> edit)
        {
            string dir = CopyArtifact(c2.Root, c2.LiteRel, NewRoot("mf"));
            var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            edit(m);
            File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
            ExpectStage(name, stage, () => V2DatasetBuilder.VerifyPublished(dir, Lite, Rel));
        }
        ManifestCase("Manifest DataSeed 43 → Manifest", V2BuildStage.Manifest, m => m.DataSeed = 43);
        ManifestCase("Manifest 물리 건수 v2_inventory_entry +1 → Counts", V2BuildStage.Counts, m => m.PhysicalRecordCounts["v2_inventory_entry"] += 1);
        ManifestCase("Manifest DB 크기 +1 → Size", V2BuildStage.Size, m => m.DataSourceSize += 1);
        ManifestCase("Manifest Shape Document → Manifest", V2BuildStage.Manifest, m => m.Shape = "Document");
        ExpectStage("LiteDB Document 아티팩트를 LiteDB × Relational로 검증 → Manifest", V2BuildStage.Manifest,
            () => V2DatasetBuilder.VerifyPublished(c2.LiteDoc.Directory, Lite, Rel));
    }

    // ---------------- 7. 발행 보호 ----------------

    static void RunPublish(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.2] 7. 실패·취소·충돌");
        if (!sets.TryGetValue((C1, Fixed), out var c1)) { Check("S100/C1 아티팩트 존재", false); return; }
        var src = c1.Source;
        var spec = c1.Spec;
        string ScaleDir(string root) => Path.Combine(root, V2DatasetPath.RootFolderName, "LiteDB", "Relational", "S100");
        bool Clean(string root) => !Directory.Exists(ScaleDir(root)) || Directory.GetFileSystemEntries(ScaleDir(root)).Length == 0;
        {
            string root = NewRoot("wf");
            int calls = 0;
            ExpectStage("쓰기 도중 실패 → Write", V2BuildStage.Write, () => V2DatasetBuilder.Build(src, spec, Lite, Rel, root,
                onStage: s => { if (s == V2BuildStage.Write && ++calls == 3) throw new IOException("주입된 쓰기 실패"); }));
            Check("쓰기 실패 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cw");
            int calls = 0;
            using (var cts = new CancellationTokenSource())
                ExpectStage("쓰기 도중 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Lite, Rel, root, cts.Token,
                    s => { if (s == V2BuildStage.Write && ++calls == 2) cts.Cancel(); }));
            Check("쓰기 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cm");
            using (var cts = new CancellationTokenSource())
                ExpectStage("발행 직전 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Lite, Rel, root, cts.Token,
                    s => { if (s == V2BuildStage.Publish) cts.Cancel(); }));
            Check("발행 직전 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string existing = c1.LiteRel.Directory;
            var before = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            ExpectStage("기존 결과물 목적지 → Conflict", V2BuildStage.Conflict, () => V2DatasetBuilder.Build(src, spec, Lite, Rel, c1.Root));
            var after = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            Check("충돌 후 기존 파일 바이트 보존·staging 없음·재검증",
                before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
                Directory.GetFileSystemEntries(Path.GetDirectoryName(existing)).All(p => !Path.GetFileName(p).StartsWith(V2DatasetPath.StagingPrefix)) &&
                !Throws(() => V2DatasetBuilder.VerifyPublished(existing, Lite, Rel), out _));
        }
    }
}
