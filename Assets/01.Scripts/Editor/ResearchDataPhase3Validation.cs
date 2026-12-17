using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LiteDB;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 3 Shape Mapper·Format Builder 검증. 시스템 임시 폴더 아래 자체 루트만 사용하고 끝나면 삭제한다.
/// 실행: Unity -batchmode -nographics -projectPath <임시 프로젝트> -executeMethod ResearchDataPhase3Validation.RunPhase3 -logFile <log>
/// </summary>
public static class ResearchDataPhase3Validation
{
    // Phase 2 기준 해시 (Seed 42, FixedV1)
    const string ExpectedHashS100C2Fixed = "43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc";
    const string ExpectedHashS100C3Fixed = "8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd";
    const ulong ExpectedRandomStateSeed42 = 0xD0B9BC28F45715F1UL;

    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const V2StorageFormat Sql = V2StorageFormat.SQLite, Lite = V2StorageFormat.LiteDB;

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();
    static string tempRoot;

    public static void RunPhase3()
    {
        int exitCode;
        tempRoot = Path.Combine(Path.GetTempPath(), "SME3_" + Guid.NewGuid().ToString("N").Substring(0, 8)); // 짧게: MAX_PATH 260
        try
        {
            passed = failed = 0;
            log.Clear();
            Directory.CreateDirectory(tempRoot);
            log.AppendLine($"[Phase3] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion}, StorageSchema={V2DatasetBuilder.StorageSchemaVersion}");
            RunSupport();
            var matrix = RunS100Matrix();
            RunNativeOrmSmoke(matrix);
            RunTypeBoundary();
            RunIntegrity(matrix);
            RunPublishFailures(matrix);
            RunS10K();
            log.AppendLine($"[Phase3] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); }
            catch (Exception ex) { Debug.LogWarning("[Phase3] 임시 폴더 정리 실패: " + ex.Message); }
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    // ---------------- 공통 ----------------

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static string Short(string s, int n = 160) => s == null ? "" : (s.Length <= n ? s : s.Substring(0, n) + "…");

    /// <summary>V2ArtifactException의 실패 단계를 확인한다.</summary>
    static V2ArtifactException ExpectStage(string name, V2BuildStage expected, Action action)
    {
        try
        {
            action();
            Check(name, false, "예외 없음");
            return null;
        }
        catch (V2ArtifactException ex)
        {
            Check(name, ex.Stage == expected, $"Stage {ex.Stage}: {ex.Message}");
            if (ex.Stage == expected) log.AppendLine("      ↳ " + Short(ex.Message));
            return ex;
        }
        catch (Exception ex)
        {
            Check(name, false, $"{ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    static bool Throws(Action action, out Exception error)
    {
        try { action(); error = null; return false; }
        catch (Exception ex) { error = ex; return true; }
    }

    static CanonicalDataSpec Spec(DataScale scale, DataComplexity c, DistributionProfile d = Fixed, int seed = 42) =>
        new CanonicalDataSpec { RuntimeScale = scale, Complexity = c, Distribution = d, DataSeed = seed };

    static DataShape ShapeOf(V2StorageFormat f) => f == Sql ? DataShape.Relational : DataShape.Document;

    static IV2FormatBuilder BuilderOf(V2StorageFormat f) => f == Sql ? (IV2FormatBuilder)new SqliteV2FormatBuilder() : new LiteDbV2FormatBuilder();

    static string NewRoot(string label)
    {
        var dir = Path.Combine(tempRoot, label + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static string FileSha(string path)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>발행된 아티팩트를 다른 루트의 같은 V2 하위 구조로 복사한다.</summary>
    static string CopyArtifact(Built b, string dstRoot)
    {
        string rel = Path.GetRelativePath(b.Root, b.Artifact.Directory);
        string dst = Path.Combine(dstRoot, rel);
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(b.Artifact.Directory)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        return dst;
    }

    static V2ArtifactHeader DummyHeader(CanonicalDataSet ds, V2StorageFormat f) => new V2ArtifactHeader
    {
        DatasetId = "v2-" + new string('0', 64),
        CanonicalStateHash = new string('0', 64), // Builder 수준 테스트: 중복 키 상태도 쓰기 단계까지 보내기 위해 해시를 계산하지 않음
        SchemaVersion = CanonicalDataSet.SchemaVersion,
        GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
        HashFormatVersion = CanonicalStateHash.FormatVersion,
        StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
        Complexity = ds.Complexity.ToString(),
        Shape = ShapeOf(f).ToString(),
        Format = f.ToString(),
    };

    /// <summary>Builder 수준 왕복: 임시 파일에 쓰고 새 연결로 읽는다.</summary>
    static V2ReadBack RoundTrip(V2StorageFormat f, CanonicalDataSet ds, string label)
    {
        string dir = NewRoot("rt_" + label);
        string path = Path.Combine(dir, label + ".db");
        var b = BuilderOf(f);
        b.Write(ds, DummyHeader(ds, f), path, CancellationToken.None, null);
        return b.Read(path);
    }

    sealed class Built
    {
        public string Root;
        public CanonicalGenerationResult Source;
        public CanonicalDataSpec Spec;
        public V2StorageFormat Format;
        public V2Artifact Artifact;
    }

    // ---------------- 1. 지원 조합 ----------------

    static void RunSupport()
    {
        log.AppendLine("[Phase3] 1. 지원 조합");
        Check("SQLite × Relational 지원", V2DatasetBuilder.IsSupported(Sql, DataShape.Relational));
        Check("LiteDB × Document 지원", V2DatasetBuilder.IsSupported(Lite, DataShape.Document));
        Check("SQLite × Document 지원 (Phase 3.1)", V2DatasetBuilder.IsSupported(Sql, DataShape.Document));
        Check("LiteDB × Relational 지원 (Phase 3.2)", V2DatasetBuilder.IsSupported(Lite, DataShape.Relational));
        Check("SQLite × Sparse 지원 (Phase 3.4)", V2DatasetBuilder.IsSupported(Sql, DataShape.Sparse));

        var res = CanonicalDataGenerator.Generate(Spec(DataScale.S100, C1));
        foreach (var (f, s) in new[] { (Lite, DataShape.Sparse) })
        {
            Check($"{f} × {s} Unsupported", !V2DatasetBuilder.IsSupported(f, s));
            string root = NewRoot("unsupported");
            ExpectStage($"{f} × {s} 빌드 → Unsupported (쓰기 전)", V2BuildStage.Unsupported,
                () => V2DatasetBuilder.Build(res, Spec(DataScale.S100, C1), f, s, root));
            Check($"{f} × {s} 출력 없음", !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName)));
        }

        string deep = NewRoot("deep");
        for (int i = 0; i < 12; i++) deep = Path.Combine(deep, "long_directory_name");
        ExpectStage("MAX_PATH 초과 출력 루트 → Path (쓰기 전)", V2BuildStage.Path,
            () => V2DatasetBuilder.Build(res, Spec(DataScale.S100, C1), Sql, DataShape.Relational, deep));
        Check("MAX_PATH 초과 시 출력 없음", !Directory.Exists(Path.Combine(deep, V2DatasetPath.RootFolderName)));
    }

    // ---------------- 2. S100 정상 매트릭스 ----------------

    static Dictionary<(DataComplexity, DistributionProfile, V2StorageFormat), Built> RunS100Matrix()
    {
        log.AppendLine("[Phase3] 2. S100 매트릭스 (Canonical 6 × 포맷 2)");
        var root = NewRoot("matrix");
        var built = new Dictionary<(DataComplexity, DistributionProfile, V2StorageFormat), Built>();
        var fixedSqlite = new Dictionary<DataComplexity, long> { [C1] = 5802, [C2] = 15402, [C3] = 23652 };
        var fixedLite = new Dictionary<DataComplexity, long> { [C1] = 5702, [C2] = 13602, [C3] = 19902 };

        Check("Seed 42 초기 RandomState = 0xD0B9BC28F45715F1 (상위 비트)", SplitMix64.StreamState(CanonicalDataGenerator.StreamWorldRandom, 42) == ExpectedRandomStateSeed42);

        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            var spec = Spec(DataScale.S100, c, d);
            var res = CanonicalDataGenerator.Generate(spec); // 한 번 생성해 두 포맷에 전달
            string logicalJsonBefore = res.Manifest.ToJson();
            foreach (var f in new[] { Sql, Lite })
            {
                string tag = $"S100/{c}/{d}/{f}";
                V2Artifact a;
                try { a = V2DatasetBuilder.Build(res, spec, f, ShapeOf(f), root); }
                catch (Exception ex) { Check($"{tag} 빌드·검증", false, ex.Message); continue; }
                built[(c, d, f)] = new Built { Root = root, Source = res, Spec = spec, Format = f, Artifact = a };

                var mf = a.Manifest;
                long physical = mf.PhysicalRecordCounts.Values.Sum();
                var lc = res.Manifest.LogicalRecordCounts;
                long expectedPhysical = f == Sql ? lc.MasterTotal + lc.RuntimeTotal + 1 : lc.MasterTotal + lc.EntityState + 2;
                Check($"{tag} 복원 해시 = 원본", a.RestoredHash == res.Manifest.CanonicalStateHash, $"{a.RestoredHash} ≠ {res.Manifest.CanonicalStateHash}");
                Check($"{tag} DatasetId·해시 원본 유지", mf.DatasetId == res.Manifest.DatasetId && mf.CanonicalStateHash == res.Manifest.CanonicalStateHash);
                Check($"{tag} Manifest Shape/Format/StorageSchemaVersion",
                    mf.Shape == ShapeOf(f).ToString() && mf.Format == f.ToString() && mf.StorageSchemaVersion == 1);
                Check($"{tag} DataSourceSize = DB 바이트", mf.DataSourceSize == new FileInfo(a.DbPath).Length && mf.DataSourceSize > 0);
                Check($"{tag} 물리 컬렉션/테이블 수 {(f == Sql ? 24 : 15)}", mf.PhysicalRecordCounts.Count == (f == Sql ? 24 : 15));
                Check($"{tag} 물리 합계 {expectedPhysical} (헤더 포함)", physical == expectedPhysical, $"{physical}");
                if (d == Fixed)
                    Check($"{tag} FixedV1 물리 합계 기준 {(f == Sql ? fixedSqlite[c] : fixedLite[c])}", physical == (f == Sql ? fixedSqlite[c] : fixedLite[c]), $"{physical}");
                Check($"{tag} DB+Manifest 두 파일만 존재", Directory.GetFileSystemEntries(a.Directory).Length == 2);
                Check($"{tag} 복원 RandomState 상위 비트 보존", a.Restored.Runtime.World.RandomState == ExpectedRandomStateSeed42);

                // 발행된 경로에서 DB와 Manifest를 다시 연다.
                V2Artifact again = null;
                Check($"{tag} 발행 경로 재개방 검증", !Throws(() => again = V2DatasetBuilder.VerifyPublished(a.Directory, f, ShapeOf(f)), out var err) && again.RestoredHash == a.RestoredHash, err?.Message);

                if (c != C1 && d == Fixed)
                    Check($"{tag} Phase 2 기준 해시", a.RestoredHash == (c == C2 ? ExpectedHashS100C2Fixed : ExpectedHashS100C3Fixed), a.RestoredHash);

                log.AppendLine($"    {tag}: Id {mf.DatasetId}, 복원 해시 {a.RestoredHash}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal}, 물리 {physical}, 크기 {mf.DataSourceSize:N0} B");
            }
            Check($"S100/{c}/{d} 원본 논리 Manifest 불변 (물리 필드 null)",
                res.Manifest.ToJson() == logicalJsonBefore && res.Manifest.Shape == null && res.Manifest.StorageSchemaVersion == null &&
                !logicalJsonBefore.Contains("StorageSchemaVersion"));
        }

        Check("12개 DB 발행", built.Count == 12 && built.Values.Select(b => b.Artifact.Directory).Distinct().Count() == 12);
        if (built.TryGetValue((C1, Fixed, Sql), out var c1f) && built.TryGetValue((C1, Weighted, Sql), out var c1w))
            Check("C1 FixedV1/WeightedV1: 해시 같고 DatasetId·경로 다름",
                c1f.Artifact.RestoredHash == c1w.Artifact.RestoredHash && c1f.Artifact.Manifest.DatasetId != c1w.Artifact.Manifest.DatasetId &&
                c1f.Artifact.Directory != c1w.Artifact.Directory && Directory.Exists(c1f.Artifact.Directory) && Directory.Exists(c1w.Artifact.Directory));
        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
            if (built.TryGetValue((c, d, Sql), out var s) && built.TryGetValue((c, d, Lite), out var l))
                Check($"S100/{c}/{d} SQLite·LiteDB 복원 해시 동일", s.Artifact.RestoredHash == l.Artifact.RestoredHash);
        return built;
    }

    // ---------------- 3. Native/ORM 공유 스모크 ----------------

    sealed class OrmEntityRow
    {
        public int entity_id { get; set; }
        public int current_hp { get; set; }
        public int max_hp { get; set; }
    }

    static void RunNativeOrmSmoke(Dictionary<(DataComplexity, DistributionProfile, V2StorageFormat), Built> matrix)
    {
        log.AppendLine("[Phase3] 3. SQLite 파일 Native/ORM 공유 스모크");
        if (!matrix.TryGetValue((C3, Fixed, Sql), out var b)) { Check("S100/C3 SQLite 아티팩트 존재", false); return; }
        var src = b.Source.DataSet.Runtime;
        string path = b.Artifact.DbPath;

        using (var orm = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
        {
            long entities = orm.ExecuteScalar<long>("SELECT count(*) FROM v2_entity_state");
            long inventory = orm.ExecuteScalar<long>("SELECT count(*) FROM v2_inventory_entry");
            long tick = orm.ExecuteScalar<long>("SELECT current_tick FROM v2_world_state WHERE id = 1");
            var rows = orm.Query<OrmEntityRow>("SELECT entity_id, current_hp, max_hp FROM v2_entity_state ORDER BY entity_id LIMIT 3");
            var expected = src.Entities.OrderBy(e => e.EntityId).Take(3).ToList();
            Check("ORM: Entity 100, Inventory 1,200, Tick 0", entities == 100 && inventory == 1200 && tick == 0, $"{entities}/{inventory}/{tick}");
            Check("ORM: Query<T> PK·HP 매핑", rows.Count == 3 &&
                rows.Zip(expected, (r, e) => r.entity_id == e.EntityId && r.current_hp == e.CurrentHp && r.max_hp == e.MaxHp).All(x => x));
        }

        using (var native = new SqliteNativeConnection(path, readOnly: true))
        {
            Check("Native: 읽기 전용 연결 열림", native.IsOpen, native.LastError);
            long count = -1;
            byte[] random = null;
            int firstInstance = -1, firstQuantity = -1;
            bool q1 = native.ExecuteQuery("SELECT count(*) FROM v2_entity_state", stmt => count = SqliteNativeConnection.GetLong(stmt, 0));
            bool q2 = native.ExecuteQuery("SELECT random_state FROM v2_world_state WHERE id = 1", stmt => random = SqliteNativeConnection.GetValue(stmt, 0) as byte[]);
            bool q3 = native.ExecuteQuery("SELECT instance_id, quantity FROM v2_inventory_entry ORDER BY instance_id LIMIT 1", stmt =>
            {
                firstInstance = SqliteNativeConnection.GetInt(stmt, 0);
                firstQuantity = SqliteNativeConnection.GetInt(stmt, 1);
            });
            var inv1 = src.Inventory.OrderBy(i => i.InstanceId).First();
            Check("Native: Entity 수·Inventory PK/수량", q1 && q3 && count == 100 && firstInstance == inv1.InstanceId && firstQuantity == inv1.Quantity,
                $"{count}, {firstInstance}/{firstQuantity}");
            Check("Native: RandomState 8바이트 LE BLOB",
                q2 && random != null && random.Length == 8 && System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(random) == ExpectedRandomStateSeed42);
        }

        Check("스모크 후 부가 파일 없음·재검증 통과",
            !Throws(() => V2DatasetBuilder.VerifyPublished(b.Artifact.Directory, Sql, DataShape.Relational), out var err), err?.Message);
    }

    // ---------------- 4. 타입·소유권 경계 ----------------

    /// <summary>Phase 1 C3 fixture + 경계 값. 비연속 Entity(1, 2, 1000)·Inventory(101~103, 1000) ID.</summary>
    internal static CanonicalDataSet BoundaryFixture()
    {
        var ds = ResearchDataValidation.BuildFixture(C3);
        var r = ds.Runtime;
        r.World.CurrentTick = 5_000_000_000L;
        r.World.CurrentTurn = 7;
        r.World.NextEntityId = 1001;
        r.World.NextInventoryInstanceId = 1001;
        r.Entities.Add(new EntityState(1000, 11, EntityType.Hero, 1, 1, 100, 0, 40, 12, 8, true));
        r.Transforms.Add(new TransformState(1000, 2, 123.456f, -0.0625f, 1e-7f));
        r.Inventory.Add(new InventoryEntry(1000, 1000, 503, 5, 100));
        r.Attributes.Add(new EntityAttribute(1000, 6, AttributeValueType.Integer, long.MinValue, 0d, null));
        r.Attributes.Add(new EntityAttribute(1000, 7, AttributeValueType.Integer, long.MaxValue, 0d, null));
        r.Attributes.Add(new EntityAttribute(1000, 8, AttributeValueType.Text, 0L, 0d, "  앞뒤 공백  "));
        r.Attributes.Add(new EntityAttribute(1000, 9, AttributeValueType.Text, 0L, 0d, "한글 漢字 🎮𝄞"));
        r.Attributes.Add(new EntityAttribute(1000, 10, AttributeValueType.Text, 0L, 0d, " "));
        r.Attributes.Add(new EntityAttribute(1000, 11, AttributeValueType.Boolean, 1L, 0d, null));
        r.Attributes.Add(new EntityAttribute(1000, 12, AttributeValueType.Real, 0L, -1.5e300, null));
        r.Attributes.Add(new EntityAttribute(1000, 13, AttributeValueType.Integer, -1L, 0d, null));
        return ds;
    }

    static void RunTypeBoundary()
    {
        log.AppendLine("[Phase3] 4. 타입·소유권 경계 (수동 fixture)");
        foreach (var f in new[] { Sql, Lite })
        {
            foreach (var c in new[] { C1, C2, C3 })
            {
                var ds = ResearchDataValidation.BuildFixture(c);
                string h = CanonicalStateHash.Compute(ds);
                V2ReadBack rb = null;
                bool ok = !Throws(() => rb = RoundTrip(f, ds, $"p1_{c}_{f}"), out var err);
                Check($"{f} Phase 1 fixture {c} 왕복 해시·검증", ok && CanonicalStateHash.Compute(rb.Data) == h && CanonicalStateValidator.Validate(rb.Data).Count == 0, err?.Message);
            }

            var src = BoundaryFixture();
            var srcIssues = CanonicalStateValidator.Validate(src);
            Check($"{f} 경계 fixture 자체 유효", srcIssues.Count == 0, string.Join("; ", srcIssues.Take(5)));
            V2ReadBack back = null;
            if (Throws(() => back = RoundTrip(f, src, $"boundary_{f}"), out var e))
            {
                Check($"{f} 경계 fixture 왕복", false, e.Message);
                continue;
            }
            var d = back.Data;
            var w = d.Runtime.World;
            EntityAttribute A(int entity, int key) => d.Runtime.Attributes.FirstOrDefault(a => a.EntityId == entity && a.AttributeId == key);

            Check($"{f} 경계 왕복 해시 일치", CanonicalStateHash.Compute(d) == CanonicalStateHash.Compute(src));
            Check($"{f} 경계 왕복 검증 이슈 없음", CanonicalStateValidator.Validate(d).Count == 0);
            Check($"{f} WorldState Tick 5e9·Turn 7·다음 ID 1001/1001/203·PRNG 0x8000000000000001",
                w.CurrentTick == 5_000_000_000L && w.CurrentTurn == 7 && w.NextEntityId == 1001 && w.NextInventoryInstanceId == 1001 &&
                w.NextStatusInstanceId == 203 && w.RandomState == 0x8000_0000_0000_0001UL);
            Check($"{f} Int64 경계 (Min, Max, -1, 3e9)",
                A(1000, 6)?.IntValue == long.MinValue && A(1000, 7)?.IntValue == long.MaxValue && A(1000, 13)?.IntValue == -1L && A(1, 1)?.IntValue == 3_000_000_000L);
            Check($"{f} 텍스트: 빈 문자열·공백·앞뒤 공백·다국어/보조 평면",
                A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞");
            Check($"{f} null 텍스트 슬롯과 타입 태그 보존",
                A(1, 1)?.TextValue == null && A(1, 1)?.ValueType == AttributeValueType.Integer && A(1, 2)?.ValueType == AttributeValueType.Real &&
                A(1, 2)?.RealValue == 0.125 && A(1000, 12)?.RealValue == -1.5e300);
            Check($"{f} Boolean false/true (IntValue 0/1)", A(1, 4)?.IntValue == 0 && A(1000, 11)?.IntValue == 1 && A(1000, 11)?.ValueType == AttributeValueType.Boolean);
            Check($"{f} 비연속 Entity ID {{1, 2, 1000}}", d.Runtime.Entities.Select(x => x.EntityId).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 1000 }));
            Check($"{f} 비연속 Inventory ID·소유자", d.Runtime.Inventory.Select(x => x.InstanceId).OrderBy(x => x).SequenceEqual(new[] { 101, 102, 103, 1000 }) &&
                d.Runtime.Inventory.Single(x => x.InstanceId == 1000).OwnerId == 1000);
            Check($"{f} float 좌표 정확 복원", d.Runtime.Transforms.Single(t => t.EntityId == 1000) is var t1000 && t1000.PosX == 123.456f && t1000.PosY == -0.0625f && t1000.PosZ == 1e-7f);
            Check($"{f} HP 0 사망 Entity 보존", d.Runtime.Entities.Single(x => x.EntityId == 2) is var e2 && e2.CurrentHp == 0 && !e2.IsAlive);
            Check($"{f} 복합 키 행 보존 (Equipment 2, Relation 2, Party 2)",
                d.Runtime.Equipment.Count == 2 && d.Runtime.Relations.Count == 2 && d.Runtime.PartyMembers.Count == 2);
        }
    }

    // ---------------- 5. 무결성 실패 ----------------

    static void RunIntegrity(Dictionary<(DataComplexity, DistributionProfile, V2StorageFormat), Built> matrix)
    {
        log.AppendLine("[Phase3] 5. 무결성 실패");

        // SQLite: DB 제약이 쓰기를 거부하고 트랜잭션이 롤백된다.
        void SqliteRejects(string name, DataComplexity c, Action<CanonicalDataSet> edit)
        {
            var ds = ResearchDataValidation.BuildFixture(c);
            edit(ds);
            string dir = NewRoot("sqlfail");
            string path = Path.Combine(dir, "fail.db");
            bool threw = Throws(() => new SqliteV2FormatBuilder().Write(ds, DummyHeader(ds, Sql), path, CancellationToken.None, null), out var err);
            long tables = -1;
            if (File.Exists(path))
                using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
                    tables = db.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master");
            Check($"SQLite {name} → 제약 위반으로 거부, 롤백 후 테이블 0",
                threw && (err?.Message ?? "").Contains("constraint") && tables == 0, $"threw={threw}, tables={tables}, {err?.Message}");
            if (threw) log.AppendLine("      ↳ " + Short(err.Message));
        }

        SqliteRejects("중복 PK (Entity 1)", C1, ds => ds.Runtime.Entities.Add(new EntityState(1, 11, EntityType.Hero, 3, 75, 100, 20, 40, 12, 8, true)));
        SqliteRejects("고아 FK (DefinitionId 999)", C1, ds => ds.Runtime.Entities[0].DefinitionId = 999);
        SqliteRejects("타 엔티티 장착 (Inventory 101 Owner → 2)", C2, ds => ds.Runtime.Inventory.First(i => i.InstanceId == 101).OwnerId = 2);

        // LiteDB: 엔진이 막지 않는 배열 내부 규칙은 역변환 검증에서 거부한다.
        void LiteRejected(string name, Action<CanonicalDataSet> edit, ValidationRule rule, string kind)
        {
            var ds = ResearchDataValidation.BuildFixture(C3);
            edit(ds);
            V2ReadBack rb = null;
            bool ok = !Throws(() => rb = RoundTrip(Lite, ds, "litefail"), out var err);
            var issues = ok ? CanonicalStateValidator.Validate(rb.Data) : new List<ValidationIssue>();
            Check($"LiteDB {name} → 역변환 검증에서 {rule}/{kind}", ok && issues.Any(i => i.Rule == rule && i.Kind == kind),
                ok ? string.Join("; ", issues.Take(5)) : err.Message);
        }

        LiteRejected("같은 문서 안 중복 복합 키 (SkillState 1/41)", ds => ds.Runtime.Skills.Add(new SkillState(1, 41, 0)), ValidationRule.DuplicateKey, nameof(SkillState));
        LiteRejected("삭제된 Entity 2 참조 (관계 1→2 잔존)", ds =>
        {
            var r = ds.Runtime;
            r.Entities.RemoveAll(e => e.EntityId == 2);
            r.Transforms.RemoveAll(e => e.EntityId == 2);
            r.Relations.RemoveAll(e => e.SourceId == 2);
            r.PartyMembers.RemoveAll(e => e.EntityId == 2);
            r.Attributes.RemoveAll(e => e.EntityId == 2);
        }, ValidationRule.MissingReference, nameof(EntityRelation));
        LiteRejected("상태이상 합산 초과 (Status 202 Stacks 3)", ds => ds.Runtime.Statuses.First(s => s.InstanceId == 202).Stacks = 3, ValidationRule.StackLimit, nameof(StatusInstance));
        {
            var ds = ResearchDataValidation.BuildFixture(C2);
            ds.Runtime.Inventory.Add(new InventoryEntry(104, 99, 501, 1, 100));
            string path = Path.Combine(NewRoot("orphan"), "orphan.db");
            bool threw = Throws(() => new LiteDbV2FormatBuilder().Write(ds, DummyHeader(ds, Lite), path, CancellationToken.None, null), out var err);
            Check("LiteDB 소유 Entity 없는 Runtime 행 → 쓰기 전 거부, 파일 없음", threw && !File.Exists(path), err?.Message);
        }

        // 저장된 스탯을 같은 타입의 다른 유효값으로 바꿔 건수는 유지한 채 실제 해시 불일치를 검출한다.
        foreach (var f in new[] { Sql, Lite })
        {
            if (!matrix.TryGetValue((C2, Fixed, f), out var b)) { Check($"{f} S100/C2 아티팩트 존재", false); continue; }
            string dir = CopyArtifact(b, NewRoot("tamper"));
            string db = Path.Combine(dir, Path.GetFileName(b.Artifact.DbPath));
            if (f == Sql)
                using (var conn = new SQLiteConnection(db, SQLiteOpenFlags.ReadWrite))
                    conn.Execute("UPDATE v2_entity_state SET attack = attack + 1 WHERE entity_id = 1");
            else
                using (var lite = new LiteDatabase(new ConnectionString { Filename = db, Connection = ConnectionType.Direct }))
                {
                    var coll = lite.GetCollection(DocumentMapper.EntitiesCollection);
                    var doc = coll.FindById(1);
                    doc["stats"].AsDocument["attack"] = new BsonValue(doc["stats"].AsDocument["attack"].AsInt32 + 1);
                    coll.Update(doc);
                    lite.Checkpoint();
                }
            ExpectStage($"{f} 저장 스탯 변경 (Attack +1) → 해시 불일치", V2BuildStage.Hash, () => V2DatasetBuilder.VerifyPublished(dir, f, ShapeOf(f)));
        }
    }

    // ---------------- 6. 발행·재개방 실패 ----------------

    static void RunPublishFailures(Dictionary<(DataComplexity, DistributionProfile, V2StorageFormat), Built> matrix)
    {
        log.AppendLine("[Phase3] 6. 발행·재개방 실패");
        if (!matrix.TryGetValue((C2, Fixed, Sql), out var sq) || !matrix.TryGetValue((C2, Fixed, Lite), out var lt) || !matrix.TryGetValue((C3, Fixed, Sql), out var sq3))
        {
            Check("기준 아티팩트 존재", false);
            return;
        }

        string Copy(Built b) => CopyArtifact(b, NewRoot("pub"));
        string DbIn(string dir) => Directory.GetFiles(dir, "*.db").Single();
        string ManifestIn(string dir) => Directory.GetFiles(dir, "*" + V2DatasetPath.ManifestExtension).Single();
        void EditManifest(string dir, Action<DatasetManifest> edit)
        {
            var m = DatasetManifest.FromJson(File.ReadAllText(ManifestIn(dir)));
            edit(m);
            File.WriteAllText(ManifestIn(dir), m.ToJson(), new UTF8Encoding(false));
        }

        var requestMismatches = new (string Field, Action<DatasetManifest> Edit)[]
        {
            (nameof(DatasetManifest.DataSeed), m => m.DataSeed += 1),
            (nameof(DatasetManifest.RuntimeEntityCount), m => m.RuntimeEntityCount += 1),
            (nameof(DatasetManifest.DistributionProfile), m => m.DistributionProfile = Weighted.ToString()),
            (nameof(DatasetManifest.MasterScale), m => m.MasterScale = "Unknown"),
            (nameof(DatasetManifest.DistributionSummary), m => m.DistributionSummary.ItemRarity.Common -= 1),
        };

        // Manifest·버전·Shape·파일 조합
        { var d = Copy(sq); EditManifest(d, m => m.StorageSchemaVersion = 2); ExpectStage("잘못된 StorageSchemaVersion → Manifest", V2BuildStage.Manifest, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        { var d = Copy(sq); EditManifest(d, m => m.SchemaVersion = 3); ExpectStage("잘못된 SchemaVersion → Manifest", V2BuildStage.Manifest, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        { var d = Copy(sq); EditManifest(d, m => m.CanonicalStateHash = new string('0', 64)); ExpectStage("Manifest 해시 변조 → 헤더 불일치", V2BuildStage.Header, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        { var d = Copy(sq); EditManifest(d, m => m.DataSourceSize += 1); ExpectStage("Manifest 크기 변조 → Size", V2BuildStage.Size, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        { var d = Copy(sq); EditManifest(d, m => m.PhysicalRecordCounts["v2_entity_state"] += 1); ExpectStage("Manifest 물리 건수 변조 → Counts", V2BuildStage.Counts, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        foreach (var (field, edit) in requestMismatches)
        {
            var d = Copy(sq);
            EditManifest(d, edit);
            ExpectStage($"재개방 Manifest {field} 불일치 → Manifest", V2BuildStage.Manifest,
                () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational));
        }
        ExpectStage("SQLite Relational 아티팩트를 SQLite × Document로 검증 → Manifest", V2BuildStage.Manifest, () => V2DatasetBuilder.VerifyPublished(sq.Artifact.Directory, Sql, DataShape.Document));
        ExpectStage("SQLite 아티팩트를 LiteDB × Document로 검증 → Manifest", V2BuildStage.Manifest, () => V2DatasetBuilder.VerifyPublished(sq.Artifact.Directory, Lite, DataShape.Document));
        {
            var d = Copy(sq);
            File.Delete(DbIn(d));
            File.Copy(sq3.Artifact.DbPath, Path.Combine(d, Path.GetFileName(sq.Artifact.DbPath)));
            ExpectStage("다른 데이터셋 DB + Manifest 조합 → Header", V2BuildStage.Header, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational));
        }
        { var d = Copy(sq); File.Delete(DbIn(d)); ExpectStage("DB 파일 누락 → Files", V2BuildStage.Files, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        { var d = Copy(lt); File.Delete(ManifestIn(d)); ExpectStage("Manifest 파일 누락 → Files", V2BuildStage.Files, () => V2DatasetBuilder.VerifyPublished(d, Lite, DataShape.Document)); }
        { var d = Copy(sq); File.WriteAllText(Path.Combine(d, Path.GetFileName(sq.Artifact.DbPath) + "-journal"), "x"); ExpectStage("부가 journal 파일 → Files", V2BuildStage.Files, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational)); }
        foreach (var b in new[] { sq, lt })
        {
            string d = Copy(b);
            File.WriteAllText(DbIn(d) + ".meta", "fileFormatVersion: 2\n");
            File.WriteAllText(ManifestIn(d) + ".meta", "fileFormatVersion: 2\n");
            var reopened = V2DatasetBuilder.VerifyPublished(d, b.Format, ShapeOf(b.Format));
            Check($"{b.Format} DB·Manifest의 Unity .meta 허용, 복원 해시 일치", reopened.RestoredHash == b.Artifact.RestoredHash);
            File.WriteAllText(Path.Combine(d, "extra.meta"), "fileFormatVersion: 2\n");
            ExpectStage($"{b.Format} 알 수 없는 .meta → Files", V2BuildStage.Files,
                () => V2DatasetBuilder.VerifyPublished(d, b.Format, ShapeOf(b.Format)));
        }
        {
            var d = Copy(sq);
            using (var conn = new SQLiteConnection(DbIn(d), SQLiteOpenFlags.ReadWrite)) conn.Execute("UPDATE v2_artifact_meta SET storage_schema_version = 2");
            ExpectStage("DB 내부 헤더 버전 변조 → Header", V2BuildStage.Header, () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational));
        }
        var missingConstraints = new[]
        {
            (Kind: "PK", Table: "v2_entity_attribute", Clause: @",\s*PRIMARY KEY \(entity_id, attribute_id\)"),
            (Kind: "FK", Table: "v2_equipment_state", Clause: @",\s*FOREIGN KEY \(entity_id, instance_id\) REFERENCES v2_inventory_entry \(owner_id, instance_id\)"),
            (Kind: "STRICT", Table: "v2_entity_attribute", Clause: @"\s+STRICT$"),
        };
        foreach (var (kind, tableName, clause) in missingConstraints)
        {
            var d = Copy(sq3);
            string dbPath = DbIn(d);
            var table = RelationalMapper.DataTables.Single(t => t.Name == tableName);
            string modifiedDdl = Regex.Replace(table.Ddl, clause, "");
            if (modifiedDdl == table.Ddl) throw new InvalidOperationException($"테스트 DDL에서 {kind} 제거 실패");

            // 실제 행은 그대로 두고 제약 하나만 제거한다. 파일 크기는 다시 계산해 검증 원인을 분리한다.
            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadWrite))
            {
                db.RunInTransaction(() =>
                {
                    db.Execute($"CREATE TEMP TABLE original_rows AS SELECT * FROM {tableName}");
                    db.Execute($"DROP TABLE {tableName}");
                    db.Execute(modifiedDdl);
                    string columns = string.Join(", ", table.Columns);
                    db.Execute($"INSERT INTO {tableName} ({columns}) SELECT {columns} FROM original_rows");
                });
            }
            EditManifest(d, m => m.DataSourceSize = new FileInfo(dbPath).Length);
            var error = ExpectStage($"SQLite {kind} 하나 누락 → ReadBack", V2BuildStage.ReadBack,
                () => V2DatasetBuilder.VerifyPublished(d, Sql, DataShape.Relational));
            Check($"SQLite {kind} 누락 진단에 테이블과 제약 포함", error?.Message.Contains($"{tableName}: {kind}") == true);
        }
        {
            var d = Copy(lt);
            using (var lite = new LiteDatabase(new ConnectionString { Filename = DbIn(d), Connection = ConnectionType.Direct }))
            {
                var coll = lite.GetCollection(DocumentMapper.EntitiesCollection);
                var doc = coll.FindById(1);
                doc["level"] = new BsonValue((long)doc["level"].AsInt32); // Int32 → Int64 타입 변조
                coll.Update(doc);
                lite.Checkpoint();
            }
            ExpectStage("LiteDB 필드 BSON 타입 변조 (Int32 → Int64) → ReadBack", V2BuildStage.ReadBack, () => V2DatasetBuilder.VerifyPublished(d, Lite, DataShape.Document));
        }
        foreach (var b in new[] { sq, lt })
        {
            var d = Copy(b);
            string db = DbIn(d);
            var bytes = File.ReadAllBytes(db);
            for (int i = bytes.Length / 3; i < bytes.Length / 3 + 8192 && i < bytes.Length; i++) bytes[i] = 0xA5;
            File.WriteAllBytes(db, bytes);
            bool threw = Throws(() => V2DatasetBuilder.VerifyPublished(d, b.Format, ShapeOf(b.Format)), out var err);
            Check($"{b.Format} 손상 데이터 → 검증 실패", threw && err is V2ArtifactException, err?.Message);
            if (err is V2ArtifactException ve) log.AppendLine($"      ↳ Stage {ve.Stage}: {Short(ve.Message)}");
        }

        // 입력 사전 검증: 출력이 시작되지 않는다.
        {
            var c2 = sq.Source;
            var c3 = sq3.Source;
            string root = NewRoot("input");
            bool NoOutput() => !Directory.Exists(Path.Combine(root, V2DatasetPath.RootFolderName));
            ExpectStage("다른 데이터셋 Manifest → Input", V2BuildStage.Input,
                () => V2DatasetBuilder.Build(new CanonicalGenerationResult(c2.DataSet, c3.Manifest), sq.Spec, Sql, DataShape.Relational, root));
            ExpectStage("다른 Seed의 요청 → Input", V2BuildStage.Input,
                () => V2DatasetBuilder.Build(c2, Spec(DataScale.S100, C2, Fixed, 43), Sql, DataShape.Relational, root));
            var badId = c2.Manifest.Clone(); badId.DatasetId = "v2-../../escape";
            ExpectStage("경로 이탈 DatasetId → Input", V2BuildStage.Input,
                () => V2DatasetBuilder.Build(new CanonicalGenerationResult(c2.DataSet, badId), sq.Spec, Sql, DataShape.Relational, root));
            var physical = c2.Manifest.Clone(); physical.Shape = "Relational";
            ExpectStage("물리 필드가 채워진 Manifest → Input", V2BuildStage.Input,
                () => V2DatasetBuilder.Build(new CanonicalGenerationResult(c2.DataSet, physical), sq.Spec, Sql, DataShape.Relational, root));
            var countsOff = c2.Manifest.Clone(); countsOff.LogicalRecordCounts.InventoryEntry += 1;
            ExpectStage("논리 건수 불일치 Manifest → Input", V2BuildStage.Input,
                () => V2DatasetBuilder.Build(new CanonicalGenerationResult(c2.DataSet, countsOff), sq.Spec, Sql, DataShape.Relational, root));
            foreach (var (field, edit) in requestMismatches)
            {
                var manifest = c2.Manifest.Clone();
                edit(manifest);
                ExpectStage($"빌드 입력 Manifest {field} 불일치 → Input", V2BuildStage.Input,
                    () => V2DatasetBuilder.Build(new CanonicalGenerationResult(c2.DataSet, manifest), sq.Spec, Sql, DataShape.Relational, root));
            }
            Check("입력 실패 후 출력 없음", NoOutput());
        }

        // 쓰기 도중 실패·취소, 이동 직전 취소: 최종 경로와 staging이 남지 않는다.
        foreach (var b in new[] { sq, lt })
        {
            string tag = b.Format.ToString();
            var shape = ShapeOf(b.Format);
            string finalDir = null;
            string ScaleDir(string root) => Path.Combine(root, V2DatasetPath.RootFolderName, tag, shape.ToString(), "S100");
            bool Clean(string root) => !Directory.Exists(ScaleDir(root)) || Directory.GetFileSystemEntries(ScaleDir(root)).Length == 0;

            {
                string root = NewRoot("writefail");
                int calls = 0;
                ExpectStage($"{tag} 쓰기 도중 실패 → Write", V2BuildStage.Write, () => V2DatasetBuilder.Build(b.Source, b.Spec, b.Format, shape, root,
                    onStage: s => { if (s == V2BuildStage.Write && ++calls == 3) throw new IOException("주입된 쓰기 실패"); }));
                Check($"{tag} 쓰기 실패 후 최종 경로·staging 없음", Clean(root));
            }
            {
                string root = NewRoot("cancelwrite");
                var cts = new CancellationTokenSource();
                int calls = 0;
                ExpectStage($"{tag} 쓰기 도중 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(b.Source, b.Spec, b.Format, shape, root, cts.Token,
                    s => { if (s == V2BuildStage.Write && ++calls == 2) cts.Cancel(); }));
                Check($"{tag} 쓰기 취소 후 최종 경로·staging 없음", Clean(root));
            }
            {
                string root = NewRoot("cancelmove");
                var cts = new CancellationTokenSource();
                ExpectStage($"{tag} 최종 이동 직전 취소 → Cancelled", V2BuildStage.Cancelled, () => V2DatasetBuilder.Build(b.Source, b.Spec, b.Format, shape, root, cts.Token,
                    s => { if (s == V2BuildStage.Publish) cts.Cancel(); }));
                Check($"{tag} 이동 직전 취소 후 최종 경로·staging 없음", Clean(root));
            }

            // 기존 결과물이 있는 목적지: 충돌로 종료하고 기존 파일을 보존한다.
            {
                string existing = b.Artifact.Directory;
                var before = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
                ExpectStage($"{tag} 기존 결과물 목적지 → Conflict", V2BuildStage.Conflict, () => V2DatasetBuilder.Build(b.Source, b.Spec, b.Format, shape, b.Root));
                var after = Directory.GetFiles(existing).ToDictionary(p => Path.GetFileName(p), p => FileSha(p));
                Check($"{tag} 충돌 후 기존 결과물 바이트 보존·재검증",
                    before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value) &&
                    !Throws(() => V2DatasetBuilder.VerifyPublished(existing, b.Format, shape), out _) &&
                    Directory.GetFileSystemEntries(Path.GetDirectoryName(existing)).All(p => !Path.GetFileName(p).StartsWith(V2DatasetPath.StagingPrefix)));
            }

            // 두 작성 요청의 동일 목적지 경합
            {
                string root = NewRoot("race");
                var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
                {
                    try { return (V2DatasetBuilder.Build(b.Source, b.Spec, b.Format, shape, root), (V2ArtifactException)null); }
                    catch (V2ArtifactException ex) { return ((V2Artifact)null, ex); }
                })).ToArray();
                Task.WaitAll(tasks);
                var results = tasks.Select(t => t.Result).ToList();
                var winner = results.Where(r => r.Item1 != null).Select(r => r.Item1).ToList();
                var losers = results.Where(r => r.Item2 != null).Select(r => r.Item2).ToList();
                finalDir = winner.FirstOrDefault()?.Directory;
                Check($"{tag} 동시 작성 2건 → 1건 발행, 1건 Conflict",
                    winner.Count == 1 && losers.Count == 1 && losers[0].Stage == V2BuildStage.Conflict,
                    string.Join("; ", losers.Select(l => $"{l.Stage}: {l.Message}")));
                Check($"{tag} 경합 후 최종 결과물 검증·staging 없음",
                    finalDir != null && !Throws(() => V2DatasetBuilder.VerifyPublished(finalDir, b.Format, shape), out _) &&
                    Directory.GetFileSystemEntries(ScaleDir(root)).Length == 1);
            }
        }
    }

    // ---------------- 7. 대표 규모 ----------------

    static void RunS10K()
    {
        log.AppendLine("[Phase3] 7. S10K/C2/FixedV1 대표 규모");
        var sw = Stopwatch.StartNew();
        var spec = Spec(DataScale.S10K, C2);
        var res = CanonicalDataGenerator.Generate(spec);
        log.AppendLine($"    생성 {sw.ElapsedMilliseconds} ms, Id {res.Manifest.DatasetId}, 원본 해시 {res.Manifest.CanonicalStateHash}");
        string root = NewRoot("s10k");
        foreach (var f in new[] { Sql, Lite })
        {
            sw.Restart();
            V2Artifact a = null;
            bool ok = !Throws(() => a = V2DatasetBuilder.Build(res, spec, f, ShapeOf(f), root), out var err);
            long ms = sw.ElapsedMilliseconds;
            if (!ok) { Check($"S10K/C2 {f} 빌드·검증", false, err.Message); continue; }
            var lc = CanonicalDataGenerator.CountRecords(a.Restored);
            Check($"S10K/C2 {f} 복원 Master 13,500 · Runtime 190,001", lc.MasterTotal == 13500 && lc.RuntimeTotal == 190001, $"{lc.MasterTotal}/{lc.RuntimeTotal}");
            Check($"S10K/C2 {f} 복원 해시 = 원본", a.RestoredHash == res.Manifest.CanonicalStateHash);
            log.AppendLine($"    S10K/C2/{f}: 빌드+검증+재개방 {ms} ms, 물리 {a.Manifest.PhysicalRecordCounts.Values.Sum():N0}, 크기 {a.Manifest.DataSourceSize:N0} B, 복원 해시 {a.RestoredHash}");
        }
        log.AppendLine("    S100K 부하: 미실행");
    }
}
