using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 3.4 SQLite × Sparse 검증. 시스템 임시 폴더 아래 자체 루트만 사용하고 끝나면 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase34Validation.RunPhase34 -logFile <log>
/// </summary>
public static class ResearchDataPhase34Validation
{
    const ulong ExpectedRandomStateSeed42 = 0xD0B9BC28F45715F1UL;
    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const V2StorageFormat Sql = V2StorageFormat.SQLite, Lite = V2StorageFormat.LiteDB;
    const DataShape Sparse = DataShape.Sparse, Rel = DataShape.Relational, Doc = DataShape.Document;
    const string Eav = "v2_entity_attribute";
    const int FreeAttributeId = 77;

    static readonly Dictionary<(DataComplexity, DistributionProfile), (string Hash, long Physical, long Eav)> Expected =
        new Dictionary<(DataComplexity, DistributionProfile), (string, long, long)>
        {
            [(C1, Fixed)] = ("f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d", 5802, 0),
            [(C1, Weighted)] = ("f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d", 5802, 0),
            [(C2, Fixed)] = ("43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc", 15402, 0),
            [(C2, Weighted)] = ("254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787", 15259, 0),
            [(C3, Fixed)] = ("8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd", 23652, 800),
            [(C3, Weighted)] = ("afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca", 23509, 800),
        };

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string tempRoot;

    public static void RunPhase34()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME34_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3.4] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunSupport();
            RunSchemaIsolation();
            var matrix = RunMatrix();
            RunSqlAccess(matrix);
            RunFixtures();
            RunPresence();
            RunWriteConstraints();
            RunSchemaTamper(matrix);
            RunDataTamper(matrix);
            RunPublish(matrix);
            log.AppendLine($"[Phase3.4] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.4] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3.4] 임시 폴더 정리 실패: " + ex.Message); }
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
        Format = Sql.ToString(),
    };

    /// <summary>저수준 Write 후 연결을 닫고 새 읽기 전용 연결의 Read로 복원한다.</summary>
    static V2ReadBack DirectRoundTrip(CanonicalDataSet ds, string label, out string path)
    {
        path = Path.Combine(NewRoot("rt"), label + ".db");
        var b = new SqliteSparseV2FormatBuilder();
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
        log.AppendLine("[Phase3.4] 1. 지원 조합·Editor 선택");
        Check("SQLite × Sparse 지원", V2DatasetBuilder.IsSupported(Sql, Sparse));
        Check("기존 네 조합 계속 지원",
            V2DatasetBuilder.IsSupported(Sql, Rel) && V2DatasetBuilder.IsSupported(Sql, Doc) && V2DatasetBuilder.IsSupported(Lite, Rel) && V2DatasetBuilder.IsSupported(Lite, Doc));
        Check("LiteDB × Sparse Unsupported", !V2DatasetBuilder.IsSupported(Lite, Sparse));
        string root = NewRoot("unsup");
        ExpectStage("LiteDB × Sparse 빌드 → Unsupported (쓰기 전)", V2BuildStage.Unsupported,
            () => V2DatasetBuilder.Build(CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1)), Spec(DataScale.S100, C1), Lite, Sparse, root));
        Check("LiteDB × Sparse 출력 없음", !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName)));

        var picked = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Sparse);
        Check("Editor: SQLite + Sparse → (SQLite, Sparse) 한 조합", picked.Length == 1 && picked[0] == (Sql, Sparse), string.Join(", ", picked));
        Check("Editor: LiteDB + Sparse → 빈 선택", V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Sparse).Length == 0);
        var all = V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All);
        Check("Editor: 전체 선택 → 다섯 조합", all.Length == 5 && all.Contains((Sql, Sparse)) && !all.Contains((Lite, Sparse)), string.Join(", ", all));
        Check("Editor: 기존 네 조합 각각 선택 유지",
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Relational).SequenceEqual(new[] { (Sql, Rel) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.SQLite, V2DBGenerator.Shapes.Document).SequenceEqual(new[] { (Sql, Doc) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Relational).SequenceEqual(new[] { (Lite, Rel) }) &&
            V2DBGenerator.SelectedStores(V2DBGenerator.Formats.LiteDB, V2DBGenerator.Shapes.Document).SequenceEqual(new[] { (Lite, Doc) }));
    }

    static void RunSchemaIsolation()
    {
        log.AppendLine("[Phase3.4] SQLite Sparse와 Relational 스키마 격리");
        var builderType = typeof(SqliteSparseV2FormatBuilder);
        const BindingFlags publicStatic = BindingFlags.Public | BindingFlags.Static;
        Check("Sparse 공개 API에서 전체 스키마·EAV 정의 참조 제거",
            builderType.GetMember("AllTables", publicStatic).Length == 0 &&
            builderType.GetMember("AttributeTable", publicStatic).Length == 0);

        var relational = RelationalMapper.AllTables.ToArray();
        var before = relational.Select(table => (Columns: table.Columns.ToArray(), table.Ddl, table.InsertSql, table.SelectSql)).ToArray();
        DirectRoundTrip(ResearchDataValidation.BuildFixture(C1), "schema_isolation", out string path);
        Check("Sparse 파일 쓰기·재개방 후 Relational 테이블·열·DDL·SQL 유지",
            RelationalMapper.AllTables.SequenceEqual(relational) && relational.Zip(before, (table, original) =>
                table.Columns.SequenceEqual(original.Columns) && table.Ddl == original.Ddl &&
                table.InsertSql == original.InsertSql && table.SelectSql == original.SelectSql).All(same => same));

        using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
        {
            const string tableDdl = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = ?";
            var shared = relational.Select((table, index) => (table.Name, before[index].Ddl)).Where(table => table.Name != Eav);
            Check("Sparse 파일: 헤더·기본 22개 DDL은 Relational과 일치하고 전용 EAV 포함 24개 테이블",
                db.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'table'") == 24 &&
                db.ExecuteScalar<string>(tableDdl, Eav) != null && shared.All(table =>
                    db.ExecuteScalar<string>(tableDdl, table.Name)?.Replace("\r\n", "\n") == table.Ddl.Replace("\r\n", "\n")));
        }
    }

    // ---------------- 2. S100 매트릭스 ----------------

    static Dictionary<(DataComplexity, DistributionProfile), Set> RunMatrix()
    {
        log.AppendLine("[Phase3.4] 2. S100 Seed 42 여섯 요청 (SQLite Sparse 발행 + 기존 네 조합 대조)");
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
                set.Sparse = V2DatasetBuilder.Build(res, spec, Sql, Sparse, root);
                others = new[]
                {
                    V2DatasetBuilder.Build(res, spec, Sql, Rel, root), V2DatasetBuilder.Build(res, spec, Sql, Doc, root),
                    V2DatasetBuilder.Build(res, spec, Lite, Rel, root), V2DatasetBuilder.Build(res, spec, Lite, Doc, root),
                };
            }
            catch (Exception ex) { Check($"{tag} 다섯 조합 빌드", false, ex.Message); continue; }
            sets[(c, d)] = set;

            V2Artifact a = null;
            bool reopened = !Throws(() => a = V2DatasetBuilder.VerifyPublished(set.Sparse.Directory, Sql, Sparse), out var err);
            Check($"{tag} 반환 후 VerifyPublished 재개방", reopened, err?.Message);
            if (!reopened) continue;

            var m = a.Manifest;
            var lc = res.Manifest.LogicalRecordCounts;
            var exp = Expected[(c, d)];
            long physical = m.PhysicalRecordCounts.Values.Sum();
            Check($"{tag} 재개방 해시 = 원본 = Manifest = Phase 3.3 기준",
                a.RestoredHash == res.Manifest.CanonicalStateHash && a.RestoredHash == Hash(a.Restored) && a.RestoredHash == exp.Hash && m.CanonicalStateHash == exp.Hash, a.RestoredHash);
            Check($"{tag} 기존 네 조합과 DatasetId·해시·논리 건수 동일",
                others.All(o => o.Manifest.DatasetId == m.DatasetId && o.RestoredHash == a.RestoredHash && CountsJson(o.Manifest.LogicalRecordCounts) == CountsJson(m.LogicalRecordCounts)));
            Check($"{tag} 복원 모델별 논리 건수 = 논리 Manifest", CountsJson(CanonicalDataGenerator.CountRecords(a.Restored)) == CountsJson(lc) && CountsJson(m.LogicalRecordCounts) == CountsJson(lc));
            Check($"{tag} Manifest SQLite/Sparse/StorageSchemaVersion 1", m.Format == "SQLite" && m.Shape == "Sparse" && m.StorageSchemaVersion == 1);
            var expectedPhysical = new SqliteSparseV2FormatBuilder().ExpectedPhysicalCounts(lc);
            Check($"{tag} 물리 테이블 24개 = 기대 건수, 합계 {exp.Physical} = M+R+1, EAV {exp.Eav}",
                m.PhysicalRecordCounts.Count == 24 && expectedPhysical.All(kv => m.PhysicalRecordCounts[kv.Key] == kv.Value) &&
                physical == exp.Physical && physical == lc.MasterTotal + lc.RuntimeTotal + 1 && m.PhysicalRecordCounts[Eav] == exp.Eav, $"{physical}, EAV {m.PhysicalRecordCounts[Eav]}");
            Check($"{tag} DataSourceSize = 실제 DB 바이트, 파일 2개 (journal/WAL/SHM 없음)",
                m.DataSourceSize == new FileInfo(a.DbPath).Length && Directory.GetFileSystemEntries(a.Directory).Length == 2);
            Check($"{tag} 경로 V2/SQLite/Sparse/S100/<DatasetId>/GameData_V2_S100_{c}_Sparse.db",
                a.Directory.EndsWith(Path.Combine("V2", "SQLite", "Sparse", "S100", m.DatasetId)) && Path.GetFileName(a.DbPath) == $"GameData_V2_S100_{c}_Sparse.db");
            Check($"{tag} 원본 논리 Manifest 불변", res.Manifest.ToJson() == logicalBefore && res.Manifest.Shape == null && res.Manifest.PhysicalRecordCounts == null);
            Check($"{tag} 복원 RandomState 상위 비트 보존", a.Restored.Runtime.World.RandomState == ExpectedRandomStateSeed42);
            log.AppendLine($"    {tag}: Id {m.DatasetId}, 해시 {a.RestoredHash}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal}, 물리 {physical} (EAV {m.PhysicalRecordCounts[Eav]}), 크기 {m.DataSourceSize:N0} B");
        }
        Check("SQLite Sparse 6개 발행, 경로 서로 다름", sets.Count == 6 && sets.Values.Select(s => s.Sparse.Directory).Distinct().Count() == 6);
        if (sets.TryGetValue((C1, Fixed), out var f1) && sets.TryGetValue((C1, Weighted), out var w1))
            Check("C1 Fixed/Weighted: 해시는 같고 DatasetId·경로는 다름",
                f1.Sparse.RestoredHash == w1.Sparse.RestoredHash && f1.Sparse.Manifest.DatasetId != w1.Sparse.Manifest.DatasetId && f1.Sparse.Directory != w1.Sparse.Directory);
        return sets;
    }

    // ---------------- 3. 실제 파일 SQL 접근 ----------------

    static void RunSqlAccess(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.4] 3. 실제 파일 SQL 접근 (sqlite-net·Native 읽기 전용)");
        if (!sets.TryGetValue((C3, Fixed), out var set)) { Check("S100/C3 SQLite Sparse 존재", false); return; }
        var attrs = set.Source.DataSet.Runtime.Attributes;
        var firstOwner = attrs.Min(x => x.EntityId);
        var first = attrs.Where(x => x.EntityId == firstOwner).OrderBy(x => x.AttributeId).First();
        string path = set.Sparse.DbPath;

        using (var orm = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
        {
            Check("sqlite-net: EAV 800행·첫 Entity 속성 수",
                orm.ExecuteScalar<long>($"SELECT count(*) FROM {Eav}") == attrs.Count &&
                orm.ExecuteScalar<long>($"SELECT count(*) FROM {Eav} WHERE entity_id = ?", firstOwner) == attrs.Count(x => x.EntityId == firstOwner));
            Check("sqlite-net: 태그별 활성 열 typeof·비활성 열 NULL",
                orm.ExecuteScalar<long>($@"SELECT count(*) FROM {Eav} WHERE
                    (value_type = 0 AND typeof(int_value) = 'integer' AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL) OR
                    (value_type = 1 AND typeof(real_value) = 'real' AND int_value IS NULL AND text_value IS NULL AND bool_value IS NULL) OR
                    (value_type = 2 AND typeof(text_value) = 'text' AND int_value IS NULL AND real_value IS NULL AND bool_value IS NULL) OR
                    (value_type = 3 AND typeof(bool_value) = 'integer' AND int_value IS NULL AND real_value IS NULL AND text_value IS NULL)") == attrs.Count);
            Check("sqlite-net: 태그별 행 수 = Canonical",
                Enumerable.Range(0, 4).All(t => orm.ExecuteScalar<long>($"SELECT count(*) FROM {Eav} WHERE value_type = ?", t) == attrs.Count(x => (int)x.ValueType == t)));
            Check("sqlite-net: 내부 인덱스만 존재 (EAV 보조 인덱스 없음)",
                orm.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'index' AND sql IS NOT NULL") == 0);
        }
        using (var native = new SqliteNativeConnection(path, readOnly: true))
        {
            Check("Native: 읽기 전용 연결 열림", native.IsOpen, native.LastError);
            long count = -1, type = -1;
            int attributeId = -1;
            bool q1 = native.ExecuteQuery($"SELECT count(*) FROM {Eav} WHERE entity_id = {firstOwner}", stmt => count = SqliteNativeConnection.GetLong(stmt, 0));
            bool q2 = native.ExecuteQuery($"SELECT attribute_id, value_type FROM {Eav} WHERE entity_id = {firstOwner} ORDER BY attribute_id LIMIT 1", stmt =>
            {
                attributeId = SqliteNativeConnection.GetInt(stmt, 0);
                type = SqliteNativeConnection.GetLong(stmt, 1);
            });
            Check("Native: 첫 Entity 속성 수·첫 키·태그", q1 && q2 && count == attrs.Count(x => x.EntityId == firstOwner) && attributeId == first.AttributeId && type == (int)first.ValueType,
                $"{count}, {attributeId}/{first.AttributeId}, {type}");
        }
    }

    // ---------------- 4. 수동·경계 fixture ----------------

    static void RunFixtures()
    {
        log.AppendLine("[Phase3.4] 4. 수동·경계 fixture (저수준 Write → 닫기 → 읽기 전용 Read)");
        foreach (var c in new[] { C1, C2, C3 })
        {
            var src = ResearchDataValidation.BuildFixture(c);
            V2ReadBack rb = null;
            string path = null;
            bool ok = !Throws(() => rb = DirectRoundTrip(src, $"p1_{c}", out path), out var err);
            Check($"Phase 1 fixture {c}: 해시·모델별 건수 일치", ok && Hash(rb.Data) == Hash(src) &&
                CountsJson(CanonicalDataGenerator.CountRecords(rb.Data)) == CountsJson(CanonicalDataGenerator.CountRecords(src)), err?.Message);
            if (ok) Check($"Phase 1 fixture {c}: EAV 물리 {src.Runtime.Attributes.Count}행 (C1/C2 빈 테이블)",
                rb.PhysicalCounts[Eav] == src.Runtime.Attributes.Count && (c == C3 || rb.PhysicalCounts[Eav] == 0) && rb.PhysicalCounts.Count == 24);
        }

        var b = ResearchDataPhase3Validation.BoundaryFixture();
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 14, AttributeValueType.Text, 0L, 0d, "2026-12-17T09:00:00+09:00"));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 19, AttributeValueType.Real, 0L, double.Epsilon, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 20, AttributeValueType.Real, 0L, double.MaxValue, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 21, AttributeValueType.Real, 0L, -double.MaxValue, null));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 22, AttributeValueType.Text, 0L, 0d, "a\0b"));
        b.Runtime.Attributes.Add(new EntityAttribute(1000, 23, AttributeValueType.Text, 0L, 0d, "\0"));
        var issues = CanonicalStateValidator.Validate(b);
        Check("경계 fixture 자체 유효 (내장 U+0000 포함)", issues.Count == 0, string.Join("; ", issues.Take(5)));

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
        Check("경계: 빈 문자열·공백·앞뒤 공백·한글/보조 평면·날짜 모양",
            A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞" &&
            A(1000, 14)?.TextValue == "2026-12-17T09:00:00+09:00");
        Check("경계: 내장 U+0000 문자열 그대로 왕복", A(1000, 22)?.TextValue == "a\0b" && A(1000, 23)?.TextValue == "\0");
        using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly))
        {
            long Bytes(int key) => db.ExecuteScalar<long>($"SELECT length(CAST(text_value AS BLOB)) FROM {Eav} WHERE entity_id = 1000 AND attribute_id = ?", key);
            Check("경계: DB TEXT 바이트 길이 보존 (U+0000 3·1바이트, 보조 평면 포함)",
                Bytes(22) == 3 && Bytes(23) == 1 && Bytes(9) == Encoding.UTF8.GetByteCount("한글 漢字 🎮𝄞"), $"{Bytes(22)}, {Bytes(23)}, {Bytes(9)}");
            Check("경계: random_state BLOB 8바이트 little-endian",
                db.ExecuteScalar<long>("SELECT count(*) FROM v2_world_state WHERE typeof(random_state) = 'blob' AND hex(random_state) = '0100000000000080'") == 1);
        }

        // 쓰기 전 거부: 파일을 만들지 않는다.
        var bad = ResearchDataValidation.BuildFixture(C3);
        bad.Runtime.Attributes.First(x => x.AttributeId == 3).TextValue = null;
        string badPath = Path.Combine(NewRoot("bad"), "bad.db");
        bool threw = Throws(() => new SqliteSparseV2FormatBuilder().Write(bad, DummyHeader(bad), badPath, CancellationToken.None, null), out var be);
        Check("원본 Text(null) → 쓰기 전 거부, 파일 없음", threw && !File.Exists(badPath), be?.Message);
        if (threw) log.AppendLine("      ↳ " + Short(be.Message));
    }

    // ---------------- 5. 키 존재와 값 슬롯 ----------------

    static void RunPresence()
    {
        log.AppendLine($"[Phase3.4] 5. 키 존재와 값 슬롯 (Entity 1, Attribute {FreeAttributeId}, 실제 파일)");
        var variants = new (string Name, EntityAttribute Attr, string Column, string TypeOf)[]
        {
            ("부재", null, null, null),
            ("Integer(0L)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 0L, 0d, null), "int_value", "integer"),
            ("Real(0d)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Real, 0L, 0d, null), "real_value", "real"),
            ("Boolean(false)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Boolean, 0L, 0d, null), "bool_value", "integer"),
            ("Text(\"\")", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Text, 0L, 0d, ""), "text_value", "text"),
        };
        var hashes = new List<string>();
        foreach (var (name, attr, column, typeOf) in variants)
        {
            var src = ResearchDataValidation.BuildFixture(C3);
            if (attr != null) src.Runtime.Attributes.Add(attr);
            V2ReadBack rb = null;
            string path = null;
            if (Throws(() => rb = DirectRoundTrip(src, "presence", out path), out var err)) { Check($"{name} 파일 왕복", false, err.Message); continue; }
            using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
            {
                long rows = db.ExecuteScalar<long>($"SELECT count(*) FROM {Eav} WHERE entity_id = 1 AND attribute_id = ?", FreeAttributeId);
                bool dbOk = attr == null ? rows == 0 :
                    rows == 1 && db.ExecuteScalar<string>($"SELECT typeof({column}) FROM {Eav} WHERE entity_id = 1 AND attribute_id = ?", FreeAttributeId) == typeOf &&
                    db.ExecuteScalar<long>($"SELECT (int_value IS NULL) + (real_value IS NULL) + (text_value IS NULL) + (bool_value IS NULL) FROM {Eav} WHERE entity_id = 1 AND attribute_id = ?", FreeAttributeId) == 3;
                var restored = rb.Data.Runtime.Attributes.FirstOrDefault(x => x.EntityId == 1 && x.AttributeId == FreeAttributeId);
                bool valueOk = attr == null ? restored == null :
                    restored != null && restored.ValueType == attr.ValueType && restored.IntValue == attr.IntValue && restored.RealValue == attr.RealValue && restored.TextValue == attr.TextValue;
                Check($"{name}: DB 행{(attr == null ? " 없음" : $" 1건·typeof({column})={typeOf}·비활성 3열 NULL")}·복원 값·자기 원본 해시", dbOk && valueOk && Hash(rb.Data) == Hash(src));
            }
            hashes.Add(Hash(rb.Data));
        }
        Check("다섯 상태의 해시가 서로 다름", hashes.Count == 5 && hashes.Distinct().Count() == 5);

        var shared = ResearchDataValidation.BuildFixture(C3);
        shared.Runtime.Attributes.Add(new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 7L, 0d, null));
        shared.Runtime.Attributes.Add(new EntityAttribute(2, FreeAttributeId, AttributeValueType.Text, 0L, 0d, "two"));
        V2ReadBack s = null;
        string sp = null;
        bool ok = !Throws(() => s = DirectRoundTrip(shared, "shared", out sp), out var se);
        long sharedRows = -1;
        if (ok) using (var db = new SQLiteConnection(sp, SQLiteOpenFlags.ReadOnly)) sharedRows = db.ExecuteScalar<long>($"SELECT count(*) FROM {Eav} WHERE attribute_id = ?", FreeAttributeId);
        Check("같은 Attribute ID를 다른 두 Entity가 사용 → DB 2행·복원 2건·해시 일치",
            ok && sharedRows == 2 && s.Data.Runtime.Attributes.Count(x => x.AttributeId == FreeAttributeId) == 2 && Hash(s.Data) == Hash(shared), se?.Message ?? $"{sharedRows}");
    }

    // ---------------- 6. 쓰기 제약 ----------------

    static void RunWriteConstraints()
    {
        log.AppendLine("[Phase3.4] 6. 쓰기 제약 (FK ON 연결에서 EAV·기본 모델 삽입 시도)");
        var src = ResearchDataValidation.BuildFixture(C3);
        string path;
        try { DirectRoundTrip(src, "constraints", out path); }
        catch (Exception ex) { Check("제약 시험 파일 준비", false, ex.Message); return; }

        using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite))
        {
            db.Execute("PRAGMA foreign_keys = ON");
            Check("FK ON 확인", db.ExecuteScalar<long>("PRAGMA foreign_keys") == 1);
            const string insert = "INSERT INTO v2_entity_attribute (entity_id, attribute_id, value_type, int_value, real_value, text_value, bool_value) VALUES (?, ?, ?, ?, ?, ?, ?)";
            void Rejects(string name, string expect, params object[] args)
            {
                bool threw = Throws(() => db.Execute(insert, args), out var err);
                bool ok = threw && err.Message.IndexOf(expect, StringComparison.OrdinalIgnoreCase) >= 0;
                Check($"EAV 거부: {name}", ok, threw ? err.Message : "삽입됨");
                if (ok) log.AppendLine("      ↳ " + Short(err.Message));
            }
            Rejects("고아 Entity 999", "FOREIGN KEY", 999, 90, 0, 1L, null, null, null);
            Rejects("중복 키 (1, 1)", "UNIQUE", 1, 1, 0, 1L, null, null, null);
            Rejects("entity_id 0", "CHECK", 0, 90, 0, 1L, null, null, null);
            Rejects("attribute_id 2^31", "CHECK", 1, 2147483648L, 0, 1L, null, null, null);
            Rejects("알 수 없는 태그 4", "CHECK", 1, 90, 4, 1L, null, null, null);
            Rejects("Integer 활성 NULL", "CHECK", 1, 90, 0, null, null, null, null);
            Rejects("Text 활성 NULL", "CHECK", 1, 90, 2, null, null, null, null);
            Rejects("두 활성 값 (Integer + real_value)", "CHECK", 1, 90, 0, 1L, 0.5, null, null);
            Rejects("Boolean에 int_value 0 (태그 불일치)", "CHECK", 1, 90, 3, 0L, null, null, null);
            Rejects("Boolean 2", "CHECK", 1, 90, 3, null, null, null, 2L);
            Rejects("Real NaN (SQLite가 NULL로 저장 → 활성 NULL)", "CHECK", 1, 90, 1, null, double.NaN, null, null);
            Rejects("Real +Infinity", "CHECK", 1, 90, 1, null, double.PositiveInfinity, null, null);
            Rejects("int_value에 숫자가 아닌 TEXT (STRICT)", "cannot store TEXT", 1, 90, 0, "abc", null, null, null);
            Rejects("real_value에 BLOB (STRICT)", "cannot store BLOB", 1, 90, 1, null, new byte[] { 1 }, null, null);
            Rejects("text_value에 BLOB (STRICT)", "cannot store BLOB", 1, 90, 2, null, null, new byte[] { 0x41 }, null);

            // 손실 없는 affinity 변환은 SQLite STRICT의 합법 입력이다. 저장 결과는 INTEGER이며 검증 기준은 저장 클래스다.
            bool affinity = !Throws(() => db.Execute(insert, 1, 91, 0, "42", null, null, null), out var ae) &&
                db.ExecuteScalar<string>($"SELECT typeof(int_value) FROM {Eav} WHERE entity_id = 1 AND attribute_id = 91") == "integer" &&
                db.ExecuteScalar<long>($"SELECT int_value FROM {Eav} WHERE entity_id = 1 AND attribute_id = 91") == 42;
            Check("숫자 문자열 '42' → STRICT affinity로 INTEGER 42 저장 (구분 기록)", affinity, ae?.Message);

            bool fk = Throws(() => db.Execute("INSERT INTO v2_inventory_entry (instance_id, owner_id, item_id, quantity, durability) VALUES (9001, 999, ?, 1, 1)",
                src.Master.ItemDefinitions[0].ItemId), out var fe) && fe.Message.Contains("FOREIGN KEY");
            Check("기본 모델 FK 거부: Inventory 소유자 999", fk, fe?.Message);
            bool tf = Throws(() => db.Execute("INSERT INTO v2_transform_state (entity_id, zone_id, pos_x, pos_y, pos_z) VALUES (999, ?, 0, 0, 0)",
                src.Master.ZoneDefinitions[0].ZoneId), out var te) && te.Message.Contains("FOREIGN KEY");
            Check("기본 모델 FK 거부: Transform Entity 999", tf, te?.Message);
        }
    }

    // ---------------- 7. 재개방 시 제약 누락 ----------------

    static string Tamper(Set set, Action<SQLiteConnection> edit)
    {
        string dir = CopyArtifact(set.Root, set.Sparse, NewRoot("tp"));
        using (var c = new SQLiteConnection(DbIn(dir), SQLiteOpenFlags.ReadWrite)) edit(c);
        // 크기 단계보다 앞 단계의 검출을 보려고 Manifest 크기는 변조 후 실제 값으로 맞춘다.
        var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
        m.DataSourceSize = new FileInfo(DbIn(dir)).Length;
        File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
        return dir;
    }

    /// <summary>유효한 기존 행을 그대로 두고 테이블 정의만 바꾼다. 다른 테이블의 FK 참조는 바꾸지 않는다.</summary>
    static void Recreate(SQLiteConnection c, string table, Func<string, string> edit)
    {
        string sql = c.ExecuteScalar<string>("SELECT sql FROM sqlite_master WHERE type = 'table' AND name = ?", table);
        string changed = edit(sql);
        if (changed == sql) throw new InvalidOperationException($"{table} DDL 변경 없음");
        c.Execute("PRAGMA foreign_keys = OFF");
        c.Execute("PRAGMA legacy_alter_table = ON");
        c.Execute($"ALTER TABLE {table} RENAME TO {table}_old");
        c.Execute(changed);
        c.Execute($"INSERT INTO {table} SELECT * FROM {table}_old");
        c.Execute($"DROP TABLE {table}_old");
    }

    static void RunSchemaTamper(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.4] 7. 재개방 시 제약 누락 (유효 행 유지, 복제본)");
        if (!sets.TryGetValue((C3, Fixed), out var c3)) { Check("기준 아티팩트 존재", false); return; }
        void Expect(string name, Action<SQLiteConnection> edit)
        {
            string dir;
            try { dir = Tamper(c3, edit); }
            catch (Exception ex) { Check(name, false, "변조 준비 실패: " + ex.Message); return; }
            using (var db = new SQLiteConnection(DbIn(dir), SQLiteOpenFlags.ReadOnly))
                if (db.ExecuteScalar<string>("PRAGMA integrity_check") != "ok" ||
                    (db.ExecuteScalar<long>($"SELECT count(*) FROM sqlite_master WHERE name = '{Eav}'") == 1 && db.ExecuteScalar<long>($"SELECT count(*) FROM {Eav}") != 800))
                { Check(name, false, "변조본 integrity·행 수가 정상이 아님 (제약만 바꾸는 시험이 아님)"); return; }
            ExpectStage(name + " → ReadBack", V2BuildStage.ReadBack, () => V2DatasetBuilder.VerifyPublished(dir, Sql, Sparse));
        }
        Expect("EAV PK 제거", c => Recreate(c, Eav, s => s.Replace("PRIMARY KEY (entity_id, attribute_id),", "")));
        Expect("EAV FK 제거", c => Recreate(c, Eav, s => s.Replace("FOREIGN KEY (entity_id) REFERENCES v2_entity_state (entity_id),", "")));
        Expect("EAV STRICT 제거", c => Recreate(c, Eav, s => s.Replace(") STRICT", ")")));
        Expect("EAV 활성/비활성 CHECK 약화 (Integer 조건 제거)", c => Recreate(c, Eav, s => s.Replace(
            "(value_type = 0 AND int_value IS NOT NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL)", "(value_type = 0)")));
        Expect("EAV 키 범위 CHECK 제거", c => Recreate(c, Eav, s => s.Replace("CHECK (entity_id BETWEEN 1 AND 2147483647)", "")));
        Expect("EAV 컬럼 선언형 변경 (text_value TEXT → ANY)", c => Recreate(c, Eav, s => s.Replace("text_value   TEXT,", "text_value   ANY,")));
        Expect("EAV NOT NULL 제거 (value_type)", c => Recreate(c, Eav, s => s.Replace("value_type   INTEGER NOT NULL", "value_type   INTEGER")));
        Expect("기본 v2_world_state STRICT 제거", c => Recreate(c, "v2_world_state", s => s.Replace(") STRICT", ")")));
        Expect("기본 v2_world_state CHECK 제거 (random_state 길이)", c => Recreate(c, "v2_world_state", s => s.Replace(" CHECK (length(random_state) = 8)", "")));
        Expect("기본 v2_party_member FK 제거", c => Recreate(c, "v2_party_member", s => s.Replace(" REFERENCES v2_entity_state (entity_id)", "")));
        Expect("EAV 보조 인덱스 추가 (버전 1에 없는 객체)", c => c.Execute($"CREATE INDEX ix_eav_attr ON {Eav} (attribute_id)"));
        Expect("예상 밖 테이블 추가", c => c.Execute("CREATE TABLE v2_extra (id INTEGER PRIMARY KEY) STRICT"));
        Expect("EAV 테이블 삭제", c => c.Execute($"DROP TABLE {Eav}"));
    }

    // ---------------- 8. 재개방 시 데이터 변조 ----------------

    static void RunDataTamper(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.4] 8. 재개방 시 데이터 변조 (제약 우회, 복제본)");
        if (!sets.TryGetValue((C3, Fixed), out var c3) || !sets.TryGetValue((C2, Fixed), out var c2) || !sets.TryGetValue((C1, Fixed), out var c1))
        { Check("기준 아티팩트 존재", false); return; }
        var attrs = c3.Source.DataSet.Runtime.Attributes;
        var intAttr = attrs.First(a => a.ValueType == AttributeValueType.Integer && a.AttributeId != EntityAttribute.LootTableAttributeId);
        var loot = attrs.FirstOrDefault(a => a.AttributeId == EntityAttribute.LootTableAttributeId);
        var textAttr = attrs.FirstOrDefault(a => a.ValueType == AttributeValueType.Text);
        string Key(EntityAttribute a) => $"entity_id = {a.EntityId} AND attribute_id = {a.AttributeId}";
        void Bypass(SQLiteConnection c) { c.Execute("PRAGMA foreign_keys = OFF"); c.Execute("PRAGMA ignore_check_constraints = ON"); }
        void Expect(string name, V2BuildStage stage, Set set, Action<SQLiteConnection> edit)
        {
            string dir;
            try { dir = Tamper(set, edit); }
            catch (Exception ex) { Check(name, false, "변조 준비 실패: " + ex.Message); return; }
            ExpectStage($"{name} → {stage}", stage, () => V2DatasetBuilder.VerifyPublished(dir, Sql, Sparse));
        }

        Expect("고아 EAV 행 (FK 끄고 Entity 999999)", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"INSERT INTO {Eav} VALUES (999999, 1, 0, 1, NULL, NULL, NULL)"); });
        Expect("Integer 행에 비활성 real_value 1.5", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"UPDATE {Eav} SET real_value = 1.5 WHERE {Key(intAttr)}"); });
        Expect("Integer 활성 NULL", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"UPDATE {Eav} SET int_value = NULL WHERE {Key(intAttr)}"); });
        Expect("태그 7", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"UPDATE {Eav} SET value_type = 7 WHERE {Key(intAttr)}"); });
        Expect("Boolean 2", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"UPDATE {Eav} SET value_type = 3, int_value = NULL, bool_value = 2 WHERE {Key(intAttr)}"); });
        Expect("entity_id 0 (키 범위)", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"INSERT INTO {Eav} VALUES (0, 1, 0, 1, NULL, NULL, NULL)"); });
        if (textAttr != null)
            Expect("Text에 잘못된 UTF-8 바이트 (0xC3)", V2BuildStage.ReadBack, c3, c => c.Execute($"UPDATE {Eav} SET text_value = CAST(x'C3' AS TEXT) WHERE {Key(textAttr)}"));
        else Check("C3 Text 속성 존재", false);
        int e1 = c2.Source.DataSet.Runtime.Entities.Min(e => e.EntityId);
        Expect("C2에 제약을 만족하는 EAV 행", V2BuildStage.ReadBack, c2, c => c.Execute($"INSERT INTO {Eav} VALUES ({e1}, {FreeAttributeId}, 0, 1, NULL, NULL, NULL)"));
        Expect("C1에 제약을 만족하는 EAV 행", V2BuildStage.ReadBack, c1, c => c.Execute($"INSERT INTO {Eav} VALUES ({c1.Source.DataSet.Runtime.Entities.Min(e => e.EntityId)}, {FreeAttributeId}, 2, NULL, NULL, '', NULL)"));
        if (loot != null)
        {
            Expect("예약 키 5가 없는 LootTable 그룹 999999", V2BuildStage.ReadBack, c3, c => c.Execute($"UPDATE {Eav} SET int_value = 999999 WHERE {Key(loot)}"));
            Expect("예약 키 5를 Real로", V2BuildStage.ReadBack, c3, c => c.Execute($"UPDATE {Eav} SET value_type = 1, int_value = NULL, real_value = {loot.IntValue}.0 WHERE {Key(loot)}"));
        }
        else Check("C3 예약 키 5 행 존재", false);
        Expect("기본 모델 Int32 범위 초과 (level 3e9)", V2BuildStage.ReadBack, c3, c => c.Execute($"UPDATE v2_entity_state SET level = 3000000000 WHERE entity_id = {e1}"));
        Expect("기본 Boolean is_alive 2", V2BuildStage.ReadBack, c3, c => { Bypass(c); c.Execute($"UPDATE v2_entity_state SET is_alive = 2 WHERE entity_id = {e1}"); });
        Expect("행 수·스키마 유지, 유효한 EAV 값 하나 변경", V2BuildStage.Hash, c3, c => c.Execute($"UPDATE {Eav} SET int_value = int_value + 1 WHERE {Key(intAttr)}"));
        Expect("헤더 Shape Relational", V2BuildStage.Header, c3, c => c.Execute("UPDATE v2_artifact_meta SET shape = 'Relational'"));
        Expect("헤더 storage_schema_version 2", V2BuildStage.Header, c3, c => c.Execute("UPDATE v2_artifact_meta SET storage_schema_version = 2"));

        void ManifestCase(string name, V2BuildStage stage, Action<DatasetManifest> edit)
        {
            string dir = CopyArtifact(c3.Root, c3.Sparse, NewRoot("mf"));
            var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            edit(m);
            File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
            ExpectStage($"{name} → {stage}", stage, () => V2DatasetBuilder.VerifyPublished(dir, Sql, Sparse));
        }
        ManifestCase("Manifest DataSeed 43", V2BuildStage.Manifest, m => m.DataSeed = 43);
        ManifestCase("Manifest Distribution WeightedV1", V2BuildStage.Manifest, m => m.DistributionProfile = Weighted.ToString());
        ManifestCase("Manifest StorageSchemaVersion 2", V2BuildStage.Manifest, m => m.StorageSchemaVersion = 2);
        ManifestCase("Manifest Shape Relational", V2BuildStage.Manifest, m => m.Shape = "Relational");
        ManifestCase("Manifest 논리 EntityAttribute +1", V2BuildStage.Counts, m => m.LogicalRecordCounts.EntityAttribute += 1);
        ManifestCase("Manifest 물리 EAV +1", V2BuildStage.Counts, m => m.PhysicalRecordCounts[Eav] += 1);
        ManifestCase("Manifest DB 크기 +1", V2BuildStage.Size, m => m.DataSourceSize += 1);
    }

    // ---------------- 9. 발행 보호 ----------------

    static void RunPublish(Dictionary<(DataComplexity, DistributionProfile), Set> sets)
    {
        log.AppendLine("[Phase3.4] 9. 발행 보호 (실패·취소·충돌)");
        if (!sets.TryGetValue((C3, Fixed), out var c3)) { Check("기준 아티팩트 존재", false); return; }
        var src = c3.Source;
        var spec = c3.Spec;
        string ScaleDir(string root) => Path.Combine(root, V2DatasetPath.RootFolderName, "SQLite", "Sparse", "S100");
        bool Clean(string root) => !Directory.Exists(ScaleDir(root)) || Directory.GetFileSystemEntries(ScaleDir(root)).Length == 0;
        {
            string root = NewRoot("wf");
            int calls = 0;
            ExpectStage("쓰기 도중 실패 → Write", V2BuildStage.Write, () => V2DatasetBuilder.Build(src, spec, Sql, Sparse, root,
                onStage: s => { if (s == V2BuildStage.Write && ++calls == 3) throw new IOException("주입된 쓰기 실패"); }));
            Check("쓰기 실패 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cw");
            int calls = 0;
            using (var cts = new CancellationTokenSource())
                ExpectStage("쓰기 도중 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Sql, Sparse, root, cts.Token,
                    s => { if (s == V2BuildStage.Write && ++calls == 2) cts.Cancel(); }));
            Check("쓰기 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string root = NewRoot("cm");
            using (var cts = new CancellationTokenSource())
                ExpectStage("발행 직전 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(src, spec, Sql, Sparse, root, cts.Token,
                    s => { if (s == V2BuildStage.Publish) cts.Cancel(); }));
            Check("발행 직전 취소 후 최종 경로·staging 없음", Clean(root));
        }
        {
            string existing = c3.Sparse.Directory;
            var before = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            ExpectStage("기존 결과물 목적지 재빌드 → Conflict", V2BuildStage.Conflict, () => V2DatasetBuilder.Build(src, spec, Sql, Sparse, c3.Root));
            var after = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
            Check("충돌 후 기존 DB·Manifest SHA-256 보존·staging 없음·재검증",
                before.Count == 2 && before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
                Directory.GetFileSystemEntries(Path.GetDirectoryName(existing)).All(p => !Path.GetFileName(p).StartsWith(V2DatasetPath.StagingPrefix)) &&
                !Throws(() => V2DatasetBuilder.VerifyPublished(existing, Sql, Sparse), out _));
        }
        bool noSidecars = sets.Values.All(s => Directory.GetFiles(s.Sparse.Directory).All(f => !f.EndsWith("-journal") && !f.EndsWith("-wal") && !f.EndsWith("-shm")));
        Check("모든 발행 디렉터리에 journal/WAL/SHM 잔여물 없음", noSidecars);
    }
}
