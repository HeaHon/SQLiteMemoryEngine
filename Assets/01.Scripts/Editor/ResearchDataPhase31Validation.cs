using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 3.1 SQLite × Document 검증. 시스템 임시 폴더 아래 자체 루트만 사용하고 끝나면 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase31Validation.RunPhase31 -logFile <log>
/// </summary>
public static class ResearchDataPhase31Validation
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

    public static void RunPhase31()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME31_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3.1] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunSupport();
            var matrix = RunMatrix();
            RunSqlAccess(matrix);
            RunFixtures();
            RunTamper(matrix);
            RunManifestAndPublish(matrix);
            log.AppendLine($"[Phase3.1] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.1] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3.1] 임시 폴더 정리 실패: " + ex.Message); }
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

    static V2ArtifactHeader DummyHeader(CanonicalDataSet ds) => new V2ArtifactHeader
    {
        DatasetId = "v2-" + new string('0', 64),
        CanonicalStateHash = new string('0', 64),
        SchemaVersion = CanonicalDataSet.SchemaVersion,
        GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
        HashFormatVersion = CanonicalStateHash.FormatVersion,
        StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
        Complexity = ds.Complexity.ToString(),
        Shape = Doc.ToString(),
        Format = Sql.ToString(),
    };

    /// <summary>소규모 fixture: Builder로 직접 쓰고 닫은 뒤 새 읽기 전용 연결로 읽는다.</summary>
    static V2ReadBack DirectRoundTrip(CanonicalDataSet ds, string label, out string path)
    {
        path = Path.Combine(NewRoot("rt"), label + ".db");
        var b = new SqliteDocumentV2FormatBuilder();
        b.Write(ds, DummyHeader(ds), path, CancellationToken.None, null);
        return b.Read(path);
    }

    static string CountsJson(LogicalRecordCounts c) => JsonConvert.SerializeObject(c);

    sealed class Set
    {
        public string Root;
        public CanonicalGenerationResult Source;
        public CanonicalDataSpec Spec;
        public V2Artifact Doc, Rel, Lite;
    }

    // ---------------- 1. 지원 조합·SQLite JSON 런타임·메뉴 ----------------

    static void RunSupport()
    {
        log.AppendLine("[Phase3.1] 1. 지원 조합·SQLite JSON 런타임·Editor 선택");
        Check("SQLite × Document 지원", V2DatasetBuilder.IsSupported(Sql, Doc));
        Check("SQLite × Relational·LiteDB × Document 계속 지원", V2DatasetBuilder.IsSupported(Sql, Rel) && V2DatasetBuilder.IsSupported(Lite, Doc));
        Check("LiteDB × Relational 지원 (Phase 3.2)", V2DatasetBuilder.IsSupported(Lite, Rel));
        Check("SQLite × Sparse 지원 (Phase 3.4)", V2DatasetBuilder.IsSupported(Sql, DataShape.Sparse));
        var res = CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1));
        foreach (var (f, s) in new[] { (Lite, DataShape.Sparse) })
        {
            string root = NewRoot("unsup");
            Check($"{f} × {s} Unsupported", !V2DatasetBuilder.IsSupported(f, s));
            ExpectStage($"{f} × {s} 빌드 → Unsupported (쓰기 전)", V2BuildStage.Unsupported, () => V2DatasetBuilder.Build(res, Spec(DataScale.S100, C1), f, s, root));
            Check($"{f} × {s} 출력 없음", !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName)));
        }

        using (var db = new SQLiteConnection(":memory:"))
        {
            string version = null;
            bool ok = !Throws(() => version = SqliteDocumentMapper.ProbeJsonSupport(db), out var err);
            Check("Unity 로드 SQLite: json_valid·json_type·json_extract·json_each 동작", ok, err?.Message);
            log.AppendLine($"    sqlite_version() = {version}");

            // DDL의 JSON·키 CHECK가 실제로 거부하는지 확인한다.
            var entities = SqliteDocumentMapper.DocumentTables.Single(t => t.Name == DocumentMapper.EntitiesCollection);
            var tag = SqliteDocumentMapper.DocumentTables.Single(t => t.Name == "v2_item_tag");
            db.Execute(entities.Ddl);
            db.Execute(tag.Ddl);
            bool Rejects(string sql, params object[] args) => Throws(() => db.Execute(sql, args), out var e) && (e.Message ?? "").Contains("CHECK");
            Check("CHECK: 정상 Entity payload 허용", !Throws(() => db.Execute("INSERT INTO v2_entities VALUES (7, ?)", "{\"_id\":7}"), out _));
            Check("CHECK: 잘못된 JSON 거부", Rejects("INSERT INTO v2_entities VALUES (8, ?)", "{\"_id\":8,"));
            Check("CHECK: 루트 배열 거부", Rejects("INSERT INTO v2_entities VALUES (9, ?)", "[9]"));
            Check("CHECK: _id 누락 거부 (NULL 통과 없음)", Rejects("INSERT INTO v2_entities VALUES (10, ?)", "{}"));
            Check("CHECK: 문자열 _id 거부", Rejects("INSERT INTO v2_entities VALUES (11, ?)", "{\"_id\":\"11\"}"));
            Check("CHECK: SQL PK ≠ _id 거부", Rejects("INSERT INTO v2_entities VALUES (12, ?)", "{\"_id\":13}"));
            Check("CHECK: JSON5 표기 거부", Rejects("INSERT INTO v2_entities VALUES (14, ?)", "{_id:14}"));
            Check("CHECK: 복합 키 TEXT _id 일치 허용·불일치 거부",
                !Throws(() => db.Execute("INSERT INTO v2_item_tag VALUES ('00000000010000000002', ?)", "{\"_id\":\"00000000010000000002\"}"), out _) &&
                Rejects("INSERT INTO v2_item_tag VALUES ('00000000010000000003', ?)", "{\"_id\":\"00000000010000000004\"}") &&
                Rejects("INSERT INTO v2_item_tag VALUES ('5', ?)", "{\"_id\":5}"));
            Check("STRICT: payload에 BLOB 거부", Throws(() => db.Execute("INSERT INTO v2_entities VALUES (15, ?)", new byte[] { 0x7B, 0x7D }), out _));
        }

        var picked = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Document);
        Check("Editor: SQLite + Document 선택 → (SQLite, Document) 한 조합", picked.Length == 1 && picked[0] == (Sql, Doc), string.Join(", ", picked));
        Check("Editor: 기존 두 조합 선택 유지",
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Relational).SequenceEqual(new[] { (Sql, Rel) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Document).SequenceEqual(new[] { (Lite, Doc) }));
        Check("Editor: 전체 선택 → 지원 조합 5개 (Phase 3.4), LiteDB + Relational → 1개 (Phase 3.2)",
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All).Length == 5 &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Relational).SequenceEqual(new[] { (Lite, Rel) }));
    }

    // ---------------- 2. S100 매트릭스 ----------------

    static Dictionary<(DataComplexity, DistributionProfile), Set> RunMatrix()
    {
        log.AppendLine("[Phase3.1] 2. S100 매트릭스 (Canonical 6 → SQLite Document·SQLite Relational·LiteDB Document)");
        var sets = new Dictionary<(DataComplexity, DistributionProfile), Set>();
        var fixedTotals = new Dictionary<DataComplexity, long> { [C1] = 5702, [C2] = 13602, [C3] = 19902 };
        string root = NewRoot("mx");

        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            string tag = $"S100/{c}/{d}";
            var spec = Spec(DataScale.S100, c, d);
            var res = CanonicalDataGenerator.Generate(spec); // 한 번 생성해 세 조합에 전달
            string logicalBefore = res.Manifest.ToJson();
            var set = new Set { Root = root, Source = res, Spec = spec };
            try
            {
                set.Doc = V2DatasetBuilder.Build(res, spec, Sql, Doc, root);
                set.Rel = V2DatasetBuilder.Build(res, spec, Sql, Rel, root);
                set.Lite = V2DatasetBuilder.Build(res, spec, Lite, Doc, root);
            }
            catch (Exception ex) { Check($"{tag} 세 조합 빌드·검증", false, ex.Message); continue; }
            sets[(c, d)] = set;

            // 발행 경로를 새 연결로 다시 열어 세 조합을 대조한다.
            V2Artifact doc = null, rel = null, lite = null;
            bool reopened = !Throws(() =>
            {
                doc = V2DatasetBuilder.VerifyPublished(set.Doc.Directory, Sql, Doc);
                rel = V2DatasetBuilder.VerifyPublished(set.Rel.Directory, Sql, Rel);
                lite = V2DatasetBuilder.VerifyPublished(set.Lite.Directory, Lite, Doc);
            }, out var err);
            Check($"{tag} 세 조합 최종 경로 재개방 검증", reopened, err?.Message);
            if (!reopened) continue;

            var m = doc.Manifest;
            var lc = res.Manifest.LogicalRecordCounts;
            long physical = m.PhysicalRecordCounts.Values.Sum();
            string original = res.Manifest.CanonicalStateHash;
            Check($"{tag} 재개방 해시: 원본 = SQLite Document = SQLite Relational = LiteDB Document",
                doc.RestoredHash == original && rel.RestoredHash == original && lite.RestoredHash == original, $"{doc.RestoredHash}/{rel.RestoredHash}/{lite.RestoredHash}");
            Check($"{tag} DatasetId 세 조합 동일", m.DatasetId == res.Manifest.DatasetId && rel.Manifest.DatasetId == m.DatasetId && lite.Manifest.DatasetId == m.DatasetId);
            string expectedCounts = CountsJson(lc);
            Check($"{tag} 복원 논리 건수 세 조합 동일",
                new[] { doc, rel, lite }.All(a => CountsJson(CanonicalDataGenerator.CountRecords(a.Restored)) == expectedCounts && CountsJson(a.Manifest.LogicalRecordCounts) == expectedCounts));
            Check($"{tag} Manifest SQLite/Document/StorageSchemaVersion 1", m.Format == "SQLite" && m.Shape == "Document" && m.StorageSchemaVersion == 1);
            Check($"{tag} 물리 테이블 15개, 합계 = MasterTotal + EntityState + 2 ({lc.MasterTotal + lc.EntityState + 2})",
                m.PhysicalRecordCounts.Count == 15 && physical == lc.MasterTotal + lc.EntityState + 2 && m.PhysicalRecordCounts["v2_entities"] == lc.EntityState, $"{physical}");
            if (d == Fixed) Check($"{tag} FixedV1 물리 합계 {fixedTotals[c]}", physical == fixedTotals[c], $"{physical}");
            Check($"{tag} DataSourceSize = DB 바이트, 파일 2개", m.DataSourceSize == new FileInfo(doc.DbPath).Length && Directory.GetFileSystemEntries(doc.Directory).Length == 2);
            Check($"{tag} 경로 V2/SQLite/Document/S100/<DatasetId>",
                doc.Directory.EndsWith(Path.Combine("V2", "SQLite", "Document", "S100", m.DatasetId)) && Path.GetFileName(doc.DbPath) == $"GameData_V2_S100_{c}_Document.db");
            Check($"{tag} 원본 논리 Manifest 불변 (물리 필드 없음)",
                res.Manifest.ToJson() == logicalBefore && res.Manifest.Shape == null && res.Manifest.Format == null &&
                res.Manifest.PhysicalRecordCounts == null && res.Manifest.DataSourceSize == null && res.Manifest.StorageSchemaVersion == null);
            Check($"{tag} 복원 RandomState 상위 비트 보존", doc.Restored.Runtime.World.RandomState == ExpectedRandomStateSeed42);
            if (d == Fixed && c != C1)
                Check($"{tag} §16.3 기준 해시", doc.RestoredHash == (c == C2 ? ExpectedHashS100C2Fixed : ExpectedHashS100C3Fixed), doc.RestoredHash);
            log.AppendLine($"    {tag}/SQLite×Document: Id {m.DatasetId}, 해시 {doc.RestoredHash}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal}, 물리 {physical} (Entity {m.PhysicalRecordCounts["v2_entities"]}), 크기 {m.DataSourceSize:N0} B (Relational {rel.Manifest.DataSourceSize:N0} B, LiteDB {lite.Manifest.DataSourceSize:N0} B)");
        }
        Check("SQLite Document 6개 묶음 발행", sets.Count == 6 && sets.Values.Select(s => s.Doc.Directory).Distinct().Count() == 6);
        return sets;
    }

    // ---------------- 3. 실제 파일 SQL 접근 (sqlite-net·Native) ----------------

    sealed class OrmHpRow
    {
        public int entity_id { get; set; }
        public int current_hp { get; set; }
    }

    static void RunSqlAccess(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.1] 3. 실제 파일 SQL 접근 (sqlite-net·Native 읽기 전용)");
        if (!sets.TryGetValue((C3, Fixed), out var set)) { Check("S100/C3 SQLite Document 존재", false); return; }
        var r = set.Source.DataSet.Runtime;
        string path = set.Doc.DbPath;
        var first = r.Entities.OrderBy(e => e.EntityId).First();
        var owner = r.Inventory[0].OwnerId;
        int firstInventory = r.Inventory.First(i => i.OwnerId == owner).InstanceId;

        using (var orm = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
        {
            long count = orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities");
            long hp = orm.ExecuteScalar<long>("SELECT json_extract(payload, '$.stats.current_hp') FROM v2_entities WHERE entity_id = ?", first.EntityId);
            Check("sqlite-net: Entity 100행·PK·$.stats.current_hp", count == 100 && hp == first.CurrentHp, $"{count}, {hp}/{first.CurrentHp}");
            var rows = orm.Query<OrmHpRow>("SELECT entity_id, json_extract(payload, '$.stats.current_hp') AS current_hp FROM v2_entities ORDER BY entity_id LIMIT 3");
            Check("sqlite-net: Query<T>로 PK·HP 매핑",
                rows.Count == 3 && rows.Zip(r.Entities.OrderBy(e => e.EntityId).Take(3), (a, e) => a.entity_id == e.EntityId && a.current_hp == e.CurrentHp).All(x => x));
            Check("json_type: is_alive Boolean 토큰 수 = 생존 Entity 수",
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE json_type(payload, '$.stats.is_alive') = 'true'") == r.Entities.Count(e => e.IsAlive) &&
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE json_type(payload, '$.stats.is_alive') IN ('true', 'false')") == 100);
            Check("json_type: 배열·객체·누락(SQL NULL) 구별",
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE json_type(payload, '$.inventory') = 'array' AND json_type(payload, '$.transform') = 'object'") == 100 &&
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE json_type(payload, '$.no_such_key') IS NULL") == 100);
            Check("json_each: 인벤토리 원소 수 = Canonical InventoryEntry",
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities, json_each(v2_entities.payload, '$.inventory')") == r.Inventory.Count);
            Check("json_each: 소유자 첫 인벤토리 instance_id",
                orm.ExecuteScalar<long>("SELECT json_extract(value, '$.instance_id') FROM v2_entities, json_each(v2_entities.payload, '$.inventory') WHERE entity_id = ? ORDER BY json_each.key LIMIT 1", owner) == firstInventory);
            Check("json_each: 속성 int_value 정수·real_value 실수·text_value null 토큰 수",
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities, json_each(v2_entities.payload, '$.attributes') WHERE json_type(value, '$.int_value') = 'integer' AND json_type(value, '$.real_value') = 'real'") == r.Attributes.Count &&
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entities, json_each(v2_entities.payload, '$.attributes') WHERE json_type(value, '$.text_value') = 'null'") == r.Attributes.Count(a => a.TextValue == null));
            Check("복합 키 Master: document_id = $._id (TEXT)",
                orm.ExecuteScalar<long>("SELECT count(*) FROM v2_item_tag WHERE json_type(payload, '$._id') = 'text' AND json_extract(payload, '$._id') = document_id") == set.Source.DataSet.Master.ItemTags.Count);
        }

        using (var native = new SqliteNativeConnection(path, readOnly: true))
        {
            Check("Native: 읽기 전용 연결 열림", native.IsOpen, native.LastError);
            long count = -1, items = -1;
            int id = -1, hp = -1;
            byte[] random = null;
            string alive = null;
            bool q = native.ExecuteQuery("SELECT count(*) FROM v2_entities", s => count = SqliteNativeConnection.GetLong(s, 0))
                && native.ExecuteQuery("SELECT entity_id, json_extract(payload, '$.stats.current_hp'), json_type(payload, '$.stats.is_alive') FROM v2_entities ORDER BY entity_id LIMIT 1", s =>
                {
                    id = SqliteNativeConnection.GetInt(s, 0);
                    hp = SqliteNativeConnection.GetInt(s, 1);
                    alive = SqliteNativeConnection.GetValue(s, 2) as string;
                })
                && native.ExecuteQuery("SELECT count(*) FROM v2_entities, json_each(v2_entities.payload, '$.inventory')", s => items = SqliteNativeConnection.GetLong(s, 0))
                && native.ExecuteQuery("SELECT random_state FROM v2_world_state WHERE id = 1", s => random = SqliteNativeConnection.GetValue(s, 0) as byte[]);
            Check("Native: PK·HP·Boolean 토큰·json_each", q && count == 100 && id == first.EntityId && hp == first.CurrentHp &&
                alive == (first.IsAlive ? "true" : "false") && items == r.Inventory.Count, $"{native.LastError} {count}/{id}/{hp}/{alive}/{items}");
            Check("Native: RandomState 8바이트 LE BLOB",
                random != null && random.Length == 8 && System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(random) == ExpectedRandomStateSeed42);
        }

        Check("SQL 접근 후 부가 파일 없음·재검증 통과", !Throws(() => V2DatasetBuilder.VerifyPublished(set.Doc.Directory, Sql, Doc), out var err), err?.Message);
    }

    // ---------------- 4. 손으로 만든 fixture ----------------

    static void RunFixtures()
    {
        log.AppendLine("[Phase3.1] 4. 수동 fixture (Builder 직접 쓰기·닫기·읽기)");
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
        Check("WorldState: Tick 5e9·Turn 7·다음 ID 1001/1001·PRNG 0x8000000000000001",
            w.CurrentTick == 5_000_000_000L && w.CurrentTurn == 7 && w.NextEntityId == 1001 && w.NextInventoryInstanceId == 1001 && w.RandomState == 0x8000_0000_0000_0001UL);
        Check("Int64: Min·Max·-1·3e9·작은 값 0도 Int64 슬롯",
            A(1000, 6)?.IntValue == long.MinValue && A(1000, 7)?.IntValue == long.MaxValue && A(1000, 13)?.IntValue == -1L && A(1, 1)?.IntValue == 3_000_000_000L && A(1000, 16)?.IntValue == 0L);
        Check("실수: -1.5e300·0.125·0.1·Epsilon 정확", A(1000, 12)?.RealValue == -1.5e300 && A(1, 2)?.RealValue == 0.125 && A(1000, 20)?.RealValue == 0.1 && A(1000, 19)?.RealValue == double.Epsilon);
        Check("Single 좌표 정확 복원", d.Runtime.Transforms.Single(t => t.EntityId == 1000) is var t1 && t1.PosX == 123.456f && t1.PosY == -0.0625f && t1.PosZ == 1e-7f);
        Check("false·0·부재: 사망 Entity is_alive false, Boolean 속성 0, null 텍스트",
            d.Runtime.Entities.Single(x => x.EntityId == 2) is var e2 && !e2.IsAlive && e2.CurrentHp == 0 &&
            A(1000, 17)?.ValueType == AttributeValueType.Boolean && A(1000, 17)?.IntValue == 0 && A(1, 1)?.TextValue == null);
        Check("문자열: 빈 문자열·공백·앞뒤 공백·다국어/보조 평면·\"null\" 문자열",
            A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞" && A(1000, 18)?.TextValue == "null");
        Check("날짜 모양 문자열·문자 그대로의 이스케이프 표기 보존",
            A(1000, 14)?.TextValue == "2026-12-17T09:00:00+09:00" && A(1000, 15)?.TextValue == @"literal A \n escape");
        Check("비연속 Entity {1, 2, 1000}·Inventory {101, 102, 103, 1000}과 소유자",
            d.Runtime.Entities.Select(x => x.EntityId).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 1000 }) &&
            d.Runtime.Inventory.Select(x => x.InstanceId).OrderBy(x => x).SequenceEqual(new[] { 101, 102, 103, 1000 }) &&
            d.Runtime.Inventory.Single(x => x.InstanceId == 1000).OwnerId == 1000);

        using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
        {
            string Types(int attr) => db.ExecuteScalar<string>(
                "SELECT json_type(value, '$.int_value') || ',' || json_type(value, '$.real_value') || ',' || json_type(value, '$.text_value') " +
                "FROM v2_entities, json_each(v2_entities.payload, '$.attributes') WHERE entity_id = 1000 AND json_extract(value, '$.attribute_id') = ?", attr);
            Check("JSON 토큰: 0 → integer, Epsilon → real, null → null, 날짜 문자열 → text",
                Types(16) == "integer,real,null" && Types(19) == "integer,real,null" && Types(14) == "integer,real,text", $"{Types(16)} / {Types(19)} / {Types(14)}");
            Check("json_extract: Int64 Min/Max가 REAL 변환 없이 정수",
                db.ExecuteScalar<long>("SELECT json_extract(value, '$.int_value') FROM v2_entities, json_each(v2_entities.payload, '$.attributes') WHERE entity_id = 1000 AND json_extract(value, '$.attribute_id') = 6") == long.MinValue &&
                db.ExecuteScalar<long>("SELECT json_extract(value, '$.int_value') FROM v2_entities, json_each(v2_entities.payload, '$.attributes') WHERE entity_id = 1000 AND json_extract(value, '$.attribute_id') = 7") == long.MaxValue);
            Check("JSON 토큰: 사망 Entity is_alive → false, 빈 배열 → []",
                db.ExecuteScalar<string>("SELECT json_type(payload, '$.stats.is_alive') FROM v2_entities WHERE entity_id = 2") == "false" &&
                db.ExecuteScalar<long>("SELECT count(*) FROM v2_entities WHERE json_type(payload, '$.party_memberships') = 'array' AND json_array_length(payload, '$.party_memberships') = 0") > 0);
        }

        // 표현할 수 없는 입력은 파일 생성 전에 거부한다.
        var bad = ResearchDataValidation.BuildFixture(C3);
        bad.Runtime.Attributes.Add(new EntityAttribute(1, 99, AttributeValueType.Text, 0L, 0d, "a\uD800b"));
        string badPath = Path.Combine(NewRoot("bad"), "surrogate.db");
        Check("고립 surrogate 텍스트 → 쓰기 전 거부, 파일 없음",
            Throws(() => new SqliteDocumentV2FormatBuilder().Write(bad, DummyHeader(bad), badPath, CancellationToken.None, null), out var se) &&
            se.Message.Contains("surrogate") && !File.Exists(badPath), se?.Message);
        var orphan = ResearchDataValidation.BuildFixture(C2);
        orphan.Runtime.Inventory.Add(new InventoryEntry(104, 99, 501, 1, 100));
        string orphanPath = Path.Combine(NewRoot("bad"), "orphan.db");
        Check("소유 Entity 없는 Runtime 행 → 쓰기 전 거부, 파일 없음",
            Throws(() => new SqliteDocumentV2FormatBuilder().Write(orphan, DummyHeader(orphan), orphanPath, CancellationToken.None, null), out _) && !File.Exists(orphanPath));
    }

    // ---------------- 5. 변조 ----------------

    static string Tamper(Set set, Action<SQLiteConnection> edit)
    {
        string dir = CopyArtifact(set.Root, set.Doc, NewRoot("tp"));
        using (var c = new SQLiteConnection(DbIn(dir), SQLiteOpenFlags.ReadWrite)) edit(c);
        return dir;
    }

    static void EditPayload(SQLiteConnection c, string table, object key, Func<string, string> change, bool ignoreChecks = false)
    {
        string col = SqliteDocumentMapper.KeyColumn(table);
        string payload = c.ExecuteScalar<string>($"SELECT payload FROM {table} WHERE {col} = ?", key);
        if (ignoreChecks) c.Execute("PRAGMA ignore_check_constraints = ON");
        if (c.Execute($"UPDATE {table} SET payload = ? WHERE {col} = ?", change(payload), key) != 1) throw new InvalidOperationException($"{table}[{key}] 변조 대상 없음");
    }

    static Func<string, string> Json(Action<JObject> edit) => p =>
    {
        var o = JObject.Parse(p);
        edit(o);
        return o.ToString(Formatting.None);
    };

    static void RunTamper(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.1] 5. 변조 (복제본)");
        if (!sets.TryGetValue((C2, Fixed), out var c2) || !sets.TryGetValue((C3, Fixed), out var c3)) { Check("기준 아티팩트 존재", false); return; }
        int e1 = c2.Source.DataSet.Runtime.Entities.Min(e => e.EntityId);
        const string E = "v2_entities";
        void Expect(string name, V2BuildStage stage, Set set, Action<SQLiteConnection> edit)
        {
            string dir;
            try { dir = Tamper(set, edit); }
            catch (Exception ex) { Check(name, false, "변조 준비 실패: " + ex.Message); return; }
            ExpectStage(name, stage, () => V2DatasetBuilder.VerifyPublished(dir, Sql, Doc));
        }

        Expect("잘못된 JSON (CHECK 무시 갱신) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, p => p.Substring(0, p.Length - 1), ignoreChecks: true));
        Expect("중복 키 (level 2회) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, p => p.Replace("\"level\":", "\"level\":1,\"level\":")));
        Expect("필수 키 누락 (level) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o.Remove("level"))));
        Expect("계약에 없는 키 추가 → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["extra"] = 1)));
        Expect("문자열 정수 (level \"5\") → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["level"] = o["level"].ToString())));
        Expect("실수 토큰 정수 (level 5.0) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["level"] = (double)(int)o["level"])));
        Expect("Int32 범위 초과 (level 3e9) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["level"] = 3_000_000_000L)));
        int attrOwner = c3.Source.DataSet.Runtime.Attributes[0].EntityId;
        Expect("Int64 범위 초과 (int_value 2^63) → ReadBack", V2BuildStage.ReadBack, c3,
            c => EditPayload(c, E, attrOwner, Json(o => o["attributes"][0]["int_value"] = new JValue(BigInteger.Pow(2, 63)))));
        int zeroOwner = c3.Source.DataSet.Runtime.Attributes.First(a => a.RealValue == 0d).EntityId;
        void ReplaceRealZero(SQLiteConnection c, string literal) => EditPayload(c, E, zeroOwner, payload =>
        {
            const string original = "\"real_value\":0.0,";
            int start = payload.IndexOf(original, StringComparison.Ordinal);
            if (start < 0) throw new InvalidOperationException("교체할 JSON 실수 0이 없음");
            return payload.Substring(0, start) + $"\"real_value\":{literal}," + payload.Substring(start + original.Length);
        });
        Expect("양수 실수 언더플로 (1e-999) → ReadBack", V2BuildStage.ReadBack, c3, c => ReplaceRealZero(c, "1e-999"));
        Expect("여러 줄 JSON의 음수 실수 언더플로 (-1E-999) → ReadBack", V2BuildStage.ReadBack, c3,
            c => ReplaceRealZero(c, "\r\n \r \n -1E-999"));
        Expect("지수 없는 소수 실수 언더플로 → ReadBack", V2BuildStage.ReadBack, c3,
            c => ReplaceRealZero(c, "0." + new string('0', 324) + "1"));
        bool acceptedZero = !Throws(() =>
        {
            string dir = Tamper(c3, c => ReplaceRealZero(c, "-0E9"));
            var manifest = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            manifest.DataSourceSize = new FileInfo(DbIn(dir)).Length;
            File.WriteAllText(ManifestIn(dir), manifest.ToJson(), new UTF8Encoding(false));
            var artifact = V2DatasetBuilder.VerifyPublished(dir, Sql, Doc);
            if (artifact.RestoredHash != c3.Doc.RestoredHash) throw new InvalidOperationException("0의 해시가 달라짐");
        }, out var zeroError);
        Check("부호와 지수가 붙은 실제 0 (-0E9) → 재개방 해시 일치", acceptedZero, zeroError?.Message);
        Expect("수치 Boolean (is_alive 1) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["stats"]["is_alive"] = 1)));
        Expect("실수 좌표가 Single로 표현 불가 (pos_x 0.1) → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o["transform"]["pos_x"] = 0.1)));
        int def1 = c2.Source.DataSet.Master.CharacterDefinitions[0].DefinitionId;
        Expect("고립 surrogate (\\ud800 이스케이프) → ReadBack", V2BuildStage.ReadBack, c2,
            c => EditPayload(c, "v2_character_definition", def1, p => p.Replace("\"name\":\"", "\"name\":\"\\ud800")));
        Expect("고립 low surrogate (\\udc00 이스케이프) → ReadBack", V2BuildStage.ReadBack, c2,
            c => EditPayload(c, "v2_character_definition", def1, p => p.Replace("\"name\":\"", "\"name\":\"\\udc00x")));
        Expect("정상 surrogate 쌍 이스케이프 (\\ud83c\\udfae)는 허용 → 값 변경으로 Hash", V2BuildStage.Hash, c2,
            c => EditPayload(c, "v2_character_definition", def1, p => p.Replace("\"name\":\"", "\"name\":\"\\ud83c\\udfae")));
        Expect("SQL PK ≠ JSON _id (CHECK 무시 갱신) → ReadBack", V2BuildStage.ReadBack, c2, c =>
        {
            c.Execute("PRAGMA ignore_check_constraints = ON");
            c.Execute($"UPDATE {E} SET entity_id = 100000 WHERE entity_id = ?", e1);
        });
        string tagKey;
        using (var db = new SQLiteConnection(c2.Doc.DbPath, SQLiteOpenFlags.ReadOnly)) tagKey = db.ExecuteScalar<string>("SELECT document_id FROM v2_item_tag ORDER BY document_id LIMIT 1");
        Expect("복합 키 구성 필드 ≠ _id (tag_id 변경) → ReadBack", V2BuildStage.ReadBack, c2,
            c => EditPayload(c, "v2_item_tag", tagKey, Json(o => o["tag_id"] = (int)o["tag_id"] + 1)));
        Expect("WorldState random_state 2바이트 (CHECK 무시) → ReadBack", V2BuildStage.ReadBack, c2, c =>
        {
            c.Execute("PRAGMA ignore_check_constraints = ON");
            c.Execute("UPDATE v2_world_state SET random_state = x'0102' WHERE id = 1");
        });
        Expect("유효 행 유지 + v2_entities CHECK 제거 → ReadBack", V2BuildStage.ReadBack, c2, c =>
        {
            c.Execute("ALTER TABLE v2_entities RENAME TO v2_entities_old");
            c.Execute("CREATE TABLE v2_entities (entity_id INTEGER NOT NULL PRIMARY KEY, payload TEXT NOT NULL) STRICT");
            c.Execute("INSERT INTO v2_entities SELECT entity_id, payload FROM v2_entities_old");
            c.Execute("DROP TABLE v2_entities_old");
        });
        Expect("유효 행 유지 + v2_world_state STRICT·CHECK 제거 → ReadBack", V2BuildStage.ReadBack, c2, c =>
        {
            c.Execute("ALTER TABLE v2_world_state RENAME TO v2_world_state_old");
            c.Execute("CREATE TABLE v2_world_state (id INTEGER NOT NULL PRIMARY KEY, current_tick INTEGER NOT NULL, current_turn INTEGER NOT NULL, random_state BLOB NOT NULL, next_entity_id INTEGER NOT NULL, next_inventory_instance_id INTEGER NOT NULL, next_status_instance_id INTEGER NOT NULL)");
            c.Execute("INSERT INTO v2_world_state SELECT * FROM v2_world_state_old");
            c.Execute("DROP TABLE v2_world_state_old");
        });
        Expect("transform 키 누락 → ReadBack", V2BuildStage.ReadBack, c2, c => EditPayload(c, E, e1, Json(o => o.Remove("transform"))));
        Expect("transform 명시적 null → Canonical 검증 (Transform 없음)", V2BuildStage.Validation, c2, c => EditPayload(c, E, e1, Json(o => o["transform"] = JValue.CreateNull())));
        Expect("고아 참조 (definition_id 999999) → Canonical 검증", V2BuildStage.Validation, c2, c => EditPayload(c, E, e1, Json(o => o["definition_id"] = 999999)));
        Expect("타입·불변 조건을 만족하는 값 변경 (attack +1) → Hash", V2BuildStage.Hash, c2,
            c => EditPayload(c, E, e1, Json(o => o["stats"]["attack"] = (int)o["stats"]["attack"] + 1)));
    }

    // ---------------- 6. Manifest·발행 ----------------

    static void RunManifestAndPublish(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.1] 6. Manifest·DB 대조와 발행 보호");
        if (!sets.TryGetValue((C2, Fixed), out var c2) || !sets.TryGetValue((C1, Fixed), out var c1)) { Check("기준 아티팩트 존재", false); return; }

        void ManifestCase(string name, V2BuildStage stage, Action<DatasetManifest> edit)
        {
            string dir = CopyArtifact(c2.Root, c2.Doc, NewRoot("mf"));
            var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            edit(m);
            File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
            ExpectStage(name, stage, () => V2DatasetBuilder.VerifyPublished(dir, Sql, Doc));
        }
        ManifestCase("Manifest DataSeed 43 → Manifest", V2BuildStage.Manifest, m => m.DataSeed = 43);
        ManifestCase("Manifest 물리 행 수 v2_entities +1 → Counts", V2BuildStage.Counts, m => m.PhysicalRecordCounts["v2_entities"] += 1);
        ManifestCase("Manifest DB 크기 +1 → Size", V2BuildStage.Size, m => m.DataSourceSize += 1);
        ManifestCase("Manifest Shape Relational → Manifest", V2BuildStage.Manifest, m => m.Shape = "Relational");

        var src = c1.Source;
        var spec = c1.Spec;
        string ScaleDir(string root) => Path.Combine(root, V2DatasetPath.RootFolderName, "SQLite", "Document", "S100");
        bool Clean(string root) => !Directory.Exists(ScaleDir(root)) || Directory.GetFileSystemEntries(ScaleDir(root)).Length == 0;
        {
            string root = NewRoot("wf");
            int calls = 0;
            ExpectStage("쓰기 도중 실패 → Write", V2BuildStage.Write, () => V2DatasetBuilder.Build(src, spec, Sql, Doc, root,
                onStage: s => { if (s == V2BuildStage.Write && ++calls == 3) throw new IOException("주입된 쓰기 실패"); }));
            Check("쓰기 실패 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cw");
            int calls = 0;
            using (var cts = new CancellationTokenSource())
                ExpectStage("쓰기 도중 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Sql, Doc, root, cts.Token,
                    s => { if (s == V2BuildStage.Write && ++calls == 2) cts.Cancel(); }));
            Check("쓰기 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cm");
            using (var cts = new CancellationTokenSource())
                ExpectStage("발행 직전 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Sql, Doc, root, cts.Token,
                    s => { if (s == V2BuildStage.Publish) cts.Cancel(); }));
            Check("발행 직전 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string existing = c1.Doc.Directory;
            var before = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            ExpectStage("기존 결과물 목적지 → Conflict", V2BuildStage.Conflict, () => V2DatasetBuilder.Build(src, spec, Sql, Doc, c1.Root));
            var after = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            Check("충돌 후 기존 파일 바이트 보존·staging 없음·재검증",
                before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
                Directory.GetFileSystemEntries(Path.GetDirectoryName(existing)).All(p => !Path.GetFileName(p).StartsWith(V2DatasetPath.StagingPrefix)) &&
                !Throws(() => V2DatasetBuilder.VerifyPublished(existing, Sql, Doc), out _));
        }
    }
}
