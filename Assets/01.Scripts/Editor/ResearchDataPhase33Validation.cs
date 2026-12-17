using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 3.3 Sparse Mapper 메모리 검증. 파일을 만들거나 DB를 열지 않는다.
/// 실행: Unity -batchmode -nographics -projectPath <격리 프로젝트> -executeMethod ResearchDataPhase33Validation.RunPhase33 -logFile <log>
/// </summary>
public static class ResearchDataPhase33Validation
{
    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;
    const DistributionProfile Fixed = DistributionProfile.FixedV1, Weighted = DistributionProfile.WeightedV1;
    const int FreeAttributeId = 77; // fixture에서 쓰지 않는 비예약 키

    static readonly Dictionary<(DataComplexity, DistributionProfile), string> Phase32Hashes = new Dictionary<(DataComplexity, DistributionProfile), string>
    {
        [(C1, Fixed)] = "f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d",
        [(C1, Weighted)] = "f3de72b970464483e5360d365d2545ea314bce1ed4c47079026fb2aef558a22d",
        [(C2, Fixed)] = "43654f353d956335fa3e0e392c15bbc8eebecefb03ab5fba5c11e50189da7acc",
        [(C2, Weighted)] = "254d57b227b7f7925fa32da2bdf8d18784cc42c488f2a5c4fa48f5cb4e7b2787",
        [(C3, Fixed)] = "8e37e67c679a54620a0d4727f0f6810d80ab60509b8fca0b0280bb5aae8ecffd",
        [(C3, Weighted)] = "afd90b167a633116b025608661077aa87bc100fc8b69bd0e868aa7600f8617ca",
    };

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();

    public static void RunPhase33()
    {
        int exitCode;
        try
        {
            passed = failed = 0;
            log.Clear();
            log.AppendLine($"[Phase3.3] Schema={CanonicalDataSet.SchemaVersion}, Generator={CanonicalDataGenerator.GeneratorVersion}, HashFormat={CanonicalStateHash.FormatVersion} (메모리 전용)");
            RunScope();
            RunManualFixtures();
            RunBoundary();
            RunPresence();
            RunOrderAndIndependence();
            RunFailures();
            RunSeed42();
            log.AppendLine($"[Phase3.3] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase3.3] 예상 밖 예외: " + ex);
            exitCode = 2;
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

    static bool Throws(Action action, out Exception error)
    {
        try { action(); error = null; return false; }
        catch (Exception ex) { error = ex; return true; }
    }

    static string Hash(CanonicalDataSet d) => CanonicalStateHash.Compute(d);
    static string CountsJson(CanonicalDataSet d) => JsonConvert.SerializeObject(CanonicalDataGenerator.CountRecords(d));

    static CanonicalDataSet RoundTrip(CanonicalDataSet d) => SparseMapper.FromSparse(SparseMapper.ToSparse(d));

    /// <summary>Sparse 행 수가 Canonical 모델별 논리 건수와 같은지 (SQLite Relational 건수 매핑 재사용, 헤더·가변 속성 제외).</summary>
    static bool RowCountsMatch(SparseDataSet s, CanonicalDataSet d, out string detail)
    {
        var lc = CanonicalDataGenerator.CountRecords(d);
        var expected = new SqliteV2FormatBuilder().ExpectedPhysicalCounts(lc);
        var diff = SparseMapper.BaseTableNames.Where(name => s.Rows[name].Count != expected[name]).Select(name => $"{name} {s.Rows[name].Count}≠{expected[name]}").ToList();
        if (s.AttributeCount != lc.EntityAttribute) diff.Add($"속성 {s.AttributeCount}≠{lc.EntityAttribute}");
        detail = string.Join("; ", diff);
        return diff.Count == 0 && s.Rows.Count == 22;
    }

    /// <summary>FromSparse가 거부하는지와 진단 문자열 포함 여부.</summary>
    static void Rejects(string name, DataComplexity c, Action<SparseDataSet> edit, string mustContain)
    {
        SparseDataSet s;
        try
        {
            s = SparseMapper.ToSparse(ResearchDataValidation.BuildFixture(c));
            edit(s);
        }
        catch (Exception ex) { Check(name, false, "준비 실패: " + ex.Message); return; }
        bool threw = Throws(() => SparseMapper.FromSparse(s), out var err);
        bool ok = threw && err is FormatException && err.Message.Contains(mustContain);
        Check(name, ok, threw ? $"{err.GetType().Name}: {err.Message}" : "예외 없음");
        if (ok) log.AppendLine("      ↳ " + Short(err.Message));
    }

    /// <summary>원본 Canonical 단계(ToSparse)에서 거부하는지.</summary>
    static void RejectsSource(string name, Func<CanonicalDataSet> make, string mustContain)
    {
        bool threw = Throws(() => SparseMapper.ToSparse(make()), out var err);
        bool ok = threw && err.Message.Contains(mustContain);
        Check(name, ok, threw ? $"{err.GetType().Name}: {err.Message}" : "예외 없음");
        if (ok) log.AppendLine("      ↳ " + Short(err.Message));
    }

    static object[] Row(SparseDataSet s, string table, int id) => s.Rows[table].First(r => (int)r[0] == id);
    static int Col(string table, string column) => Array.IndexOf(RelationalMapper.DataTables.Single(t => t.Name == table).Columns, column);

    // ---------------- 1. 범위 ----------------

    static void RunScope()
    {
        log.AppendLine("[Phase3.3] 1. 범위 (Phase 3.5 이후 SQLite·LiteDB × Sparse 지원)");
        Check("SQLite × Sparse (Phase 3.4)·LiteDB × Sparse (Phase 3.5) 지원",
            V2DatasetBuilder.IsSupported(V2StorageFormat.SQLite, DataShape.Sparse) && V2DatasetBuilder.IsSupported(V2StorageFormat.LiteDB, DataShape.Sparse));
        Check("Editor 전체 선택은 6개 조합 (Phase 3.5)", V2DBGenerator.SelectedStores(V2DBGenerator.Formats.All, V2DBGenerator.Shapes.All).Length == 6);
        var relationalTables = RelationalMapper.DataTables.ToArray();
        var expectedNames = relationalTables.Where(table => table.Name != SparseMapper.AttributeTable).Select(table => table.Name).ToArray();
        var columnsBefore = relationalTables.Select(table => table.Columns.ToArray()).ToArray();
        var insertBefore = relationalTables.Select(table => table.InsertSql).ToArray();
        var selectBefore = relationalTables.Select(table => table.SelectSql).ToArray();
        var names = SparseMapper.BaseTableNames;
        Check("기본 모델 22개와 순서 유지 (v2_entity_attribute 제외)", names.Count == 22 && names.SequenceEqual(expectedNames));
        Check("Sparse 공개 API에서 BaseTables 스키마 참조 제거",
            typeof(SparseMapper).GetMember("BaseTables", BindingFlags.Public | BindingFlags.Static).Length == 0);

        bool writeBlocked = !(names is IList<string> list)
            || (Throws(() => list[0] = "changed_by_sparse_caller", out var error) && error is NotSupportedException);
        Check("Sparse 기본 모델 이름 목록의 쓰기 차단", writeBlocked && names.SequenceEqual(expectedNames));
        Check("Sparse 이름 변경 시도 후 Relational Mapper 테이블·열·SQL 유지",
            RelationalMapper.DataTables.SequenceEqual(relationalTables)
            && relationalTables.Select((table, index) => table.Columns.SequenceEqual(columnsBefore[index])).All(same => same)
            && relationalTables.Select(table => table.InsertSql).SequenceEqual(insertBefore)
            && relationalTables.Select(table => table.SelectSql).SequenceEqual(selectBefore));
    }

    // ---------------- 2. Phase 1 수동 fixture ----------------

    static void RunManualFixtures()
    {
        log.AppendLine("[Phase3.3] 2. Phase 1 수동 fixture C1~C3");
        foreach (var c in new[] { C1, C2, C3 })
        {
            var src = ResearchDataValidation.BuildFixture(c);
            SparseDataSet s = null;
            CanonicalDataSet back = null;
            bool ok = !Throws(() => { s = SparseMapper.ToSparse(src); back = SparseMapper.FromSparse(s); }, out var err);
            Check($"{c} 왕복 해시·모델별 건수 일치", ok && Hash(back) == Hash(src) && CountsJson(back) == CountsJson(src) && back.Complexity == c, err?.Message);
            if (!ok) continue;
            Check($"{c} Sparse 행 수 = 모델별 논리 건수 (비활성 모델은 빈 목록)", RowCountsMatch(s, src, out var detail), detail);
            if (c != C3) Check($"{c} 가변 속성 0건", s.AttributeCount == 0 && s.Attributes.Count == 0);
            else Check("C3 가변 속성 소유자별 키 (1: {1,2,3,4}, 2: {5})",
                s.Attributes[1].Keys.OrderBy(k => k).SequenceEqual(new[] { 1, 2, 3, 4 }) && s.Attributes[2].Keys.SequenceEqual(new[] { 5 }));
        }
    }

    // ---------------- 3. 경계 fixture ----------------

    static void RunBoundary()
    {
        log.AppendLine("[Phase3.3] 3. 경계 fixture");
        var src = ResearchDataPhase3Validation.BoundaryFixture();
        src.Runtime.Attributes.Add(new EntityAttribute(1000, 14, AttributeValueType.Text, 0L, 0d, "2026-12-17T09:00:00+09:00"));
        src.Runtime.Attributes.Add(new EntityAttribute(1000, 19, AttributeValueType.Real, 0L, double.Epsilon, null));
        src.Runtime.Attributes.Add(new EntityAttribute(1000, 20, AttributeValueType.Real, 0L, 0d, null));
        var issues = CanonicalStateValidator.Validate(src);
        Check("경계 fixture 자체 유효", issues.Count == 0, string.Join("; ", issues.Take(5)));

        SparseDataSet s = null;
        CanonicalDataSet d = null;
        if (Throws(() => { s = SparseMapper.ToSparse(src); d = SparseMapper.FromSparse(s); }, out var e)) { Check("경계 fixture 왕복", false, e.Message); return; }
        var w = d.Runtime.World;
        EntityAttribute A(int entity, int key) => d.Runtime.Attributes.FirstOrDefault(a => a.EntityId == entity && a.AttributeId == key);

        Check("해시·모델별 건수 일치", Hash(d) == Hash(src) && CountsJson(d) == CountsJson(src));
        Check("WorldState: Tick 5e9·Turn 7·다음 ID 1001/1001/203·PRNG 0x8000000000000001",
            w.CurrentTick == 5_000_000_000L && w.CurrentTurn == 7 && w.NextEntityId == 1001 && w.NextInventoryInstanceId == 1001 && w.NextStatusInstanceId == 203 && w.RandomState == 0x8000_0000_0000_0001UL);
        var rs = (byte[])Row(s, "v2_world_state", 1)[Col("v2_world_state", "random_state")];
        Check("Sparse random_state = 8바이트 little-endian", rs.Length == 8 && rs[0] == 0x01 && rs[7] == 0x80);
        Check("Int64 경계: Min·Max·-1·3e9 (Sparse 값은 long)",
            A(1000, 6)?.IntValue == long.MinValue && A(1000, 7)?.IntValue == long.MaxValue && A(1000, 13)?.IntValue == -1L && A(1, 1)?.IntValue == 3_000_000_000L &&
            s.Attributes[1000][6].Value is long lmin && lmin == long.MinValue);
        Check("실수: -1.5e300·Epsilon·0d", A(1000, 12)?.RealValue == -1.5e300 && A(1000, 19)?.RealValue == double.Epsilon && A(1000, 20)?.RealValue == 0d && A(1000, 20)?.ValueType == AttributeValueType.Real);
        Check("정밀 Single 좌표", d.Runtime.Transforms.Single(t => t.EntityId == 1000) is var t1 && t1.PosX == 123.456f && t1.PosY == -0.0625f && t1.PosZ == 1e-7f);
        Check("0 HP·false: 사망 Entity와 Boolean 속성 false",
            d.Runtime.Entities.Single(x => x.EntityId == 2) is var e2 && e2.CurrentHp == 0 && !e2.IsAlive &&
            A(1, 4)?.ValueType == AttributeValueType.Boolean && A(1, 4)?.IntValue == 0 && s.Attributes[1][4].Value is bool bf && !bf);
        Check("문자열: 빈 문자열·공백·앞뒤 공백·한글/보조 평면·날짜 모양",
            A(1, 3)?.TextValue == "" && A(1000, 10)?.TextValue == " " && A(1000, 8)?.TextValue == "  앞뒤 공백  " && A(1000, 9)?.TextValue == "한글 漢字 🎮𝄞" &&
            A(1000, 14)?.TextValue == "2026-12-17T09:00:00+09:00");
        Check("비활성 슬롯 복원: Integer→Text null·Real 0, Text→Int 0",
            A(1000, 6)?.TextValue == null && A(1000, 6)?.RealValue == 0d && A(1000, 9)?.IntValue == 0L && A(1000, 9)?.RealValue == 0d);
        Check("비연속 Entity {1, 2, 1000}·Inventory {101, 102, 103, 1000}과 소유자",
            d.Runtime.Entities.Select(x => x.EntityId).OrderBy(x => x).SequenceEqual(new[] { 1, 2, 1000 }) &&
            d.Runtime.Inventory.Select(x => x.InstanceId).OrderBy(x => x).SequenceEqual(new[] { 101, 102, 103, 1000 }) &&
            d.Runtime.Inventory.Single(x => x.InstanceId == 1000).OwnerId == 1000);
        Check("복합 키 행 보존 (Equipment·Relation·Party 2건씩)", d.Runtime.Equipment.Count == 2 && d.Runtime.Relations.Count == 2 && d.Runtime.PartyMembers.Count == 2);
    }

    // ---------------- 4. 존재 여부 ----------------

    static void RunPresence()
    {
        log.AppendLine($"[Phase3.3] 4. 존재 여부 (Entity 1, Attribute {FreeAttributeId})");
        var variants = new (string Name, EntityAttribute Attr)[]
        {
            ("부재", null),
            ("Integer(0L)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 0L, 0d, null)),
            ("Real(0d)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Real, 0L, 0d, null)),
            ("Boolean(false)", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Boolean, 0L, 0d, null)),
            ("Text(\"\")", new EntityAttribute(1, FreeAttributeId, AttributeValueType.Text, 0L, 0d, "")),
        };
        var hashes = new List<string>();
        foreach (var (name, attr) in variants)
        {
            var src = ResearchDataValidation.BuildFixture(C3);
            if (attr != null) src.Runtime.Attributes.Add(attr);
            SparseDataSet s = null;
            CanonicalDataSet back = null;
            if (Throws(() => { s = SparseMapper.ToSparse(src); back = SparseMapper.FromSparse(s); }, out var err)) { Check($"{name} 왕복", false, err.Message); continue; }
            var restored = back.Runtime.Attributes.FirstOrDefault(a => a.EntityId == 1 && a.AttributeId == FreeAttributeId);
            bool present = s.Attributes[1].TryGetValue(FreeAttributeId, out var sv);
            bool valueOk = attr == null
                ? !present && restored == null
                : present && sv.ValueType == attr.ValueType && restored != null && restored.ValueType == attr.ValueType &&
                  restored.IntValue == attr.IntValue && restored.RealValue == attr.RealValue && restored.TextValue == attr.TextValue &&
                  sv.Value.GetType() == (attr.ValueType == AttributeValueType.Integer ? typeof(long) : attr.ValueType == AttributeValueType.Real ? typeof(double) :
                                         attr.ValueType == AttributeValueType.Boolean ? typeof(bool) : typeof(string));
            Check($"{name}: Sparse 표현·복원 값·자기 원본 해시 일치", valueOk && Hash(back) == Hash(src), present ? sv.ToString() : "키 없음");
            hashes.Add(Hash(back));
        }
        Check("다섯 상태의 해시가 서로 다름", hashes.Count == 5 && hashes.Distinct().Count() == 5);
        Rejects("Text(null) 활성 값 → 역변환 거부", C3, s => s.Attributes[1][FreeAttributeId] = SparseAttributeValue.Text(null), "활성 값이 null");
        Rejects("null 값 항목 → 역변환 거부", C3, s => s.Attributes[1][FreeAttributeId] = null, "값 항목이 null");
    }

    // ---------------- 5. 순서·독립성 ----------------

    static void RunOrderAndIndependence()
    {
        log.AppendLine("[Phase3.3] 5. 순서·독립성");
        var src = ResearchDataPhase3Validation.BoundaryFixture();
        string h = Hash(src);

        var reversed = ResearchDataPhase3Validation.BoundaryFixture();
        reversed.Runtime.Entities.Reverse();
        reversed.Runtime.Attributes.Reverse();
        reversed.Runtime.Inventory.Reverse();
        Check("Canonical 입력 열거 순서 역전 → 같은 해시", Hash(RoundTrip(reversed)) == h);

        var s = SparseMapper.ToSparse(src);
        var shuffled = new SparseDataSet { Complexity = s.Complexity };
        foreach (var kv in s.Rows.Reverse()) shuffled.Rows.Add(kv.Key, Enumerable.Reverse(kv.Value).ToList());
        foreach (var owner in s.Attributes.Reverse())
            shuffled.Attributes.Add(owner.Key, owner.Value.Reverse().ToDictionary(x => x.Key, x => x.Value));
        Check("Sparse 모델·행·Entity·속성 키 순서 역전 → 같은 해시", Hash(SparseMapper.FromSparse(shuffled)) == h);

        // 변환 후 원본의 변경 가능한 레코드를 바꿔도 이미 만든 Sparse 데이터에 영향이 없어야 한다.
        var live = ResearchDataPhase3Validation.BoundaryFixture();
        var snapshot = SparseMapper.ToSparse(live);
        live.Runtime.Entities.First(e => e.EntityId == 1).CurrentHp -= 1;
        live.Runtime.Attributes.First(a => a.AttributeId == 1).IntValue = 42;
        live.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = "changed";
        live.Runtime.World.RandomState = 1UL;
        live.Runtime.World.CurrentTick = 1;
        var restored = SparseMapper.FromSparse(snapshot);
        Check("변환 후 원본 레코드 변경이 Sparse 복원에 영향 없음", Hash(restored) == h && Hash(live) != h);
        var rs = (byte[])Row(snapshot, "v2_world_state", 1)[Col("v2_world_state", "random_state")];
        rs[0] ^= 0xFF;
        Check("복원 후 Sparse byte[] 변경이 복원 Canonical과 독립", Hash(restored) == h && Hash(SparseMapper.FromSparse(snapshot)) != h);

        var shared = ResearchDataValidation.BuildFixture(C3);
        shared.Runtime.Attributes.Add(new EntityAttribute(1, FreeAttributeId, AttributeValueType.Integer, 7L, 0d, null));
        shared.Runtime.Attributes.Add(new EntityAttribute(2, FreeAttributeId, AttributeValueType.Text, 0L, 0d, "two"));
        var sb = RoundTrip(shared);
        Check("같은 Attribute ID를 서로 다른 Entity가 사용 → 둘 다 보존",
            sb.Runtime.Attributes.Count(a => a.AttributeId == FreeAttributeId) == 2 &&
            sb.Runtime.Attributes.Single(a => a.EntityId == 1 && a.AttributeId == FreeAttributeId).IntValue == 7L &&
            sb.Runtime.Attributes.Single(a => a.EntityId == 2 && a.AttributeId == FreeAttributeId).TextValue == "two" && Hash(sb) == Hash(shared));
        var custom = ResearchDataValidation.BuildFixture(C3);
        custom.Runtime.Attributes.Add(new EntityAttribute(1, 123_456_789, AttributeValueType.Real, 0L, 2.5, null));
        Check("생성기 목록 밖의 양의 Attribute ID 왕복", Hash(RoundTrip(custom)) == Hash(custom));
    }

    // ---------------- 6. 실패 ----------------

    static void RunFailures()
    {
        log.AppendLine("[Phase3.3] 6. 실패");
        const string E = "v2_entity_state", T = "v2_transform_state", W = "v2_world_state";

        // 모델·행·필드
        Rejects("필수 모델 행 목록 누락 (Transform)", C1, s => s.Rows.Remove(T), "모델 행 목록 누락");
        Rejects("행 목록 null", C1, s => s.Rows["v2_item_definition"] = null, "행 목록이 null");
        Rejects("예상 밖 모델", C1, s => s.Rows["v2_extra"] = new List<object[]>(), "예상 밖 모델");
        Rejects("가변 속성 테이블을 행으로 → 예상 밖 모델", C3, s => s.Rows[SparseMapper.AttributeTable] = new List<object[]>(), "예상 밖 모델");
        Rejects("행이 null", C1, s => s.Rows[E][0] = null, "행이 null");
        Rejects("열 수 오류 (Entity 열 하나 부족)", C1, s => s.Rows[E][0] = s.Rows[E][0].Take(10).ToArray(), "열 10개");
        Rejects("필수 필드 null (Entity level)", C1, s => s.Rows[E][0][Col(E, "level")] = null, "level: 필수 필드 null");
        Rejects("필수 필드 null (Master name)", C1, s => s.Rows["v2_character_definition"][0][1] = null, "name: 필수 필드 null");
        Rejects("타입 오류: Int32 자리에 long (level)", C1, s => s.Rows[E][0][Col(E, "level")] = 3L, "level: I32");
        Rejects("타입 오류: Int32 자리에 문자열 (current_hp)", C1, s => s.Rows[E][0][Col(E, "current_hp")] = "75", "current_hp: I32");
        Rejects("타입 오류: is_alive에 long 1", C1, s => s.Rows[E][0][Col(E, "is_alive")] = 1L, "is_alive: Bool");
        Rejects("타입 오류: current_tick에 int", C1, s => s.Rows[W][0][Col(W, "current_tick")] = 10, "current_tick: I64");
        Rejects("random_state 7바이트", C1, s => s.Rows[W][0][Col(W, "random_state")] = new byte[7], "길이 7");
        Rejects("좌표가 Single로 표현 불가 (0.1)", C1, s => s.Rows[T][0][Col(T, "pos_x")] = 0.1, "Single");
        Rejects("좌표 NaN", C1, s => s.Rows[T][0][Col(T, "pos_y")] = double.NaN, "유한 실수");
        Rejects("Master 이름의 고립 surrogate", C1, s => s.Rows["v2_character_definition"][0][1] = "a\uDC00", "surrogate");
        Rejects("필수 행 누락: WorldState 0건", C1, s => s.Rows[W].Clear(), "1건이어야 함");
        Rejects("WorldState 두 건", C1, s => s.Rows[W].Add((object[])s.Rows[W][0].Clone()), "1건이어야 함");
        Rejects("Entity당 Transform 중복", C1, s => s.Rows[T].Add((object[])s.Rows[T][0].Clone()), "DuplicateKey");
        Rejects("Entity의 Transform 누락", C1, s => s.Rows[T].RemoveAt(0), "TransformCardinality");
        Rejects("필수 Entity 행 누락 (Transform만 남음)", C1, s => s.Rows[E].RemoveAt(0), "MissingReference");
        Rejects("정의되지 않은 Complexity", C1, s => s.Complexity = (DataComplexity)99, "Complexity");

        // 가변 속성 키·태그·값
        Rejects("고아 Entity 속성", C3, s => s.Attributes[9999] = new Dictionary<int, SparseAttributeValue> { [1] = SparseAttributeValue.Integer(1) }, "Entity 9999");
        Rejects("Entity ID 0", C3, s => s.Attributes[0] = new Dictionary<int, SparseAttributeValue> { [1] = SparseAttributeValue.Integer(1) }, "Entity ID는 양수");
        Rejects("Attribute ID 0", C3, s => s.Attributes[1][0] = SparseAttributeValue.Integer(1), "Attribute ID는 양수");
        Rejects("C1 가변 속성", C1, s => s.Attributes[1] = new Dictionary<int, SparseAttributeValue> { [FreeAttributeId] = SparseAttributeValue.Integer(1) }, "C1_Low에는 가변 속성");
        Rejects("C2 가변 속성", C2, s => s.Attributes[1] = new Dictionary<int, SparseAttributeValue> { [FreeAttributeId] = SparseAttributeValue.Text("x") }, "C2_Mid에는 가변 속성");
        Rejects("Boolean(0L) 태그/값 불일치", C3, s => s.Attributes[1][4] = new SparseAttributeValue(AttributeValueType.Boolean, 0L), "Boolean 태그와 다른");
        Rejects("Integer(false) 태그/값 불일치", C3, s => s.Attributes[1][1] = new SparseAttributeValue(AttributeValueType.Integer, false), "Integer 태그와 다른");
        Rejects("Integer(int 0) 폭 불일치", C3, s => s.Attributes[1][1] = new SparseAttributeValue(AttributeValueType.Integer, 0), "Integer 태그와 다른");
        Rejects("Real(\"0\") 태그/값 불일치", C3, s => s.Attributes[1][2] = new SparseAttributeValue(AttributeValueType.Real, "0"), "Real 태그와 다른");
        Rejects("Text(1L) 태그/값 불일치", C3, s => s.Attributes[1][3] = new SparseAttributeValue(AttributeValueType.Text, 1L), "Text 태그와 다른");
        Rejects("정의되지 않은 타입 태그", C3, s => s.Attributes[1][1] = new SparseAttributeValue((AttributeValueType)9, 1L), "타입 태그 9");
        Rejects("Real NaN", C3, s => s.Attributes[1][2] = SparseAttributeValue.Real(double.NaN), "유한한 실수");
        Rejects("Real +Infinity", C3, s => s.Attributes[1][2] = SparseAttributeValue.Real(double.PositiveInfinity), "유한한 실수");
        Rejects("Text 고립 surrogate", C3, s => s.Attributes[1][3] = SparseAttributeValue.Text("x\uD800"), "surrogate");
        Rejects("키 5에 Real 값", C3, s => s.Attributes[2][EntityAttribute.LootTableAttributeId] = SparseAttributeValue.Real(71d), "LootTableId는 양수 int Integer");
        Rejects("키 5가 없는 LootTable 그룹", C3, s => s.Attributes[2][EntityAttribute.LootTableAttributeId] = SparseAttributeValue.Integer(999_999), "그룹 없음");
        Rejects("키 5가 Int32 범위 초과", C3, s => s.Attributes[2][EntityAttribute.LootTableAttributeId] = SparseAttributeValue.Integer(1L << 40), "LootTableId는 양수 int Integer");

        // 원본 Canonical 단계
        RejectsSource("원본 중복 속성 키", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C3);
            d.Runtime.Attributes.Add(new EntityAttribute(1, 1, AttributeValueType.Integer, 9L, 0d, null));
            return d;
        }, "DuplicateKey");
        RejectsSource("원본 잘못된 비활성 슬롯 (Integer에 Real 1.5)", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C3);
            d.Runtime.Attributes.First(a => a.AttributeId == 1).RealValue = 1.5;
            return d;
        }, "AttributeValue");
        RejectsSource("원본 Text(null)", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C3);
            d.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = null;
            return d;
        }, "AttributeValue");
        RejectsSource("원본 C2 가변 속성", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C2);
            d.Runtime.Attributes.Add(new EntityAttribute(1, 1, AttributeValueType.Integer, 1L, 0d, null));
            return d;
        }, "EntityAttribute");
        RejectsSource("원본 고아 속성", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C3);
            d.Runtime.Attributes.Add(new EntityAttribute(9999, 1, AttributeValueType.Integer, 1L, 0d, null));
            return d;
        }, "MissingReference");
        RejectsSource("원본 문자열 고립 surrogate", () =>
        {
            var d = ResearchDataValidation.BuildFixture(C3);
            d.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = "\uD800";
            return d;
        }, "surrogate");

        // 올바른 값 하나만 바꾸면 해시가 달라진다.
        var src = ResearchDataValidation.BuildFixture(C3);
        var sp = SparseMapper.ToSparse(src);
        sp.Attributes[1][1] = SparseAttributeValue.Integer(3_000_000_001L);
        CanonicalDataSet changed = null;
        bool ok = !Throws(() => changed = SparseMapper.FromSparse(sp), out var err);
        Check("유효한 가변 값 하나 변경 → 복원 성공·해시 다름", ok && Hash(changed) != Hash(src), err?.Message);
    }

    // ---------------- 7. Seed 42 S100 ----------------

    static void RunSeed42()
    {
        log.AppendLine("[Phase3.3] 7. Seed 42 S100 여섯 요청 메모리 왕복");
        foreach (var c in new[] { C1, C2, C3 })
        foreach (var d in new[] { Fixed, Weighted })
        {
            string tag = $"S100/{c}/{d}";
            var res = CanonicalDataGenerator.Generate(new CanonicalDataSpec { RuntimeScale = DataScale.S100, Complexity = c, Distribution = d, DataSeed = 42 });
            SparseDataSet s = null;
            CanonicalDataSet back = null;
            if (Throws(() => { s = SparseMapper.ToSparse(res.DataSet); back = SparseMapper.FromSparse(s); }, out var err)) { Check($"{tag} 왕복", false, err.Message); continue; }
            string h = Hash(back);
            var manifestCounts = JsonConvert.SerializeObject(res.Manifest.LogicalRecordCounts);
            Check($"{tag} 복원 해시 = 원본 = Phase 3.2 기준", h == res.Manifest.CanonicalStateHash && h == Hash(res.DataSet) && h == Phase32Hashes[(c, d)], h);
            Check($"{tag} 복원 모델별 건수 = 논리 Manifest", CountsJson(back) == manifestCounts);
            Check($"{tag} Sparse 행 수·가변 속성 수 = 모델별 건수", RowCountsMatch(s, res.DataSet, out var detail), detail);
            var lc = res.Manifest.LogicalRecordCounts;
            log.AppendLine($"    {tag}: 해시 {h}, 논리 M{lc.MasterTotal}/R{lc.RuntimeTotal}, 기본 행 {s.Rows.Values.Sum(r => r.Count)}, 가변 속성 {s.AttributeCount} (Entity {s.Attributes.Count})");
        }
    }
}
