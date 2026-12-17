using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>가변 속성 값 하나: 타입 태그와 활성 값 (Integer→long, Real→double, Text→string, Boolean→bool). 검증은 SparseMapper.FromSparse가 한다.</summary>
    public sealed class SparseAttributeValue
    {
        public AttributeValueType ValueType { get; }
        public object Value { get; }

        public SparseAttributeValue(AttributeValueType valueType, object value)
        {
            ValueType = valueType;
            Value = value;
        }

        public static SparseAttributeValue Integer(long value) => new SparseAttributeValue(AttributeValueType.Integer, value);
        public static SparseAttributeValue Real(double value) => new SparseAttributeValue(AttributeValueType.Real, value);
        public static SparseAttributeValue Text(string value) => new SparseAttributeValue(AttributeValueType.Text, value);
        public static SparseAttributeValue Boolean(bool value) => new SparseAttributeValue(AttributeValueType.Boolean, value);

        public override string ToString() => $"{ValueType}({Value ?? "null"})";
    }

    /// <summary>
    /// 엔진 독립 Sparse 메모리 표현 (Phase 3.3).
    /// 기본 22개 모델은 RelationalMapper 테이블명·컬럼 순서의 행으로, C3 EntityAttribute만 EntityId → AttributeId → 값으로 둔다.
    /// 행 값은 RelationalMapper.ToRows의 CLR 타입(int, long, double, bool, string, byte[])이다.
    /// </summary>
    public sealed class SparseDataSet
    {
        public DataComplexity Complexity;
        public Dictionary<string, List<object[]>> Rows = new Dictionary<string, List<object[]>>(StringComparer.Ordinal);
        public Dictionary<int, Dictionary<int, SparseAttributeValue>> Attributes = new Dictionary<int, Dictionary<int, SparseAttributeValue>>();

        public int AttributeCount => Attributes.Values.Sum(a => a?.Count ?? 0);
    }

    /// <summary>CanonicalDataSet ↔ SparseDataSet 메모리 변환. 양방향 모두 CanonicalStateValidator로 검증한다.</summary>
    public static class SparseMapper
    {
        public const string AttributeTable = "v2_entity_attribute";

        enum Kind { I32, I64, F64, F32, Bool, Str, Bin8 }

        /// <summary>RelationalMapper 컬럼 타입 계약 (가변 속성 테이블 제외). 나열하지 않은 컬럼은 Int32.</summary>
        static readonly Dictionary<string, Kind> ColumnKinds = new Dictionary<string, Kind>(StringComparer.Ordinal)
        {
            ["current_tick"] = Kind.I64,
            ["is_alive"] = Kind.Bool,
            ["pos_x"] = Kind.F32, ["pos_y"] = Kind.F32, ["pos_z"] = Kind.F32,
            ["name"] = Kind.Str,
            ["random_state"] = Kind.Bin8,
        };

        static Kind KindOf(string column) => ColumnKinds.TryGetValue(column, out var k) ? k : Kind.I32;

        /// <summary>
        /// SQLite INTEGER 저장 값(long)을 기본 행 계약 타입으로 되돌린다 (Phase 3.4 SQLite Sparse 읽기).
        /// current_tick → long, is_alive → bool (0/1만), 그 밖의 정수 열 → int (Int32 범위만). INTEGER가 아닌 열이면 거부한다.
        /// </summary>
        internal static object FromSqliteInteger(string column, long value, string ctx)
        {
            switch (KindOf(column))
            {
                case Kind.I64: return value;
                case Kind.Bool:
                    if (value != 0 && value != 1) throw new FormatException($"{ctx}: Boolean 열 값 {value} (0/1이어야 함)");
                    return value == 1;
                case Kind.I32:
                    if (value < int.MinValue || value > int.MaxValue) throw new FormatException($"{ctx}: Int32 범위 밖 {value}");
                    return (int)value;
                default:
                    throw new FormatException($"{ctx}: {KindOf(column)} 열에 INTEGER 값");
            }
        }

        // 컬럼 순서를 재사용하되 RelationalMapper의 스키마 배열과 참조를 공유하지 않는다.
        static readonly RelationalTable[] BaseTables = RelationalMapper.DataTables
            .Where(table => table.Name != AttributeTable)
            .Select(table => new RelationalTable(table.Name, (string[])table.Columns.Clone(), table.OrderBy, table.Ddl))
            .ToArray();

        /// <summary>가변 속성을 뺀 기본 모델 이름을 행 매핑 순서로 제공한다.</summary>
        public static IReadOnlyList<string> BaseTableNames { get; } = Array.AsReadOnly(BaseTables.Select(table => table.Name).ToArray());

        // ---------------- Canonical → Sparse ----------------

        public static SparseDataSet ToSparse(CanonicalDataSet data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (!Enum.IsDefined(typeof(DataComplexity), data.Complexity)) throw new InvalidOperationException($"정의되지 않은 Complexity {(int)data.Complexity}");
            var issues = CanonicalStateValidator.Validate(data);
            if (issues.Count > 0) throw new InvalidOperationException($"원본 Canonical 검증 이슈 {issues.Count}건: " + string.Join("; ", issues.Take(5)));

            var sparse = new SparseDataSet { Complexity = data.Complexity };
            foreach (var t in BaseTables)
            {
                var rows = new List<object[]>();
                foreach (var row in RelationalMapper.ToRows(data, t))
                {
                    var copy = new object[row.Length];
                    for (int i = 0; i < row.Length; i++)
                    {
                        // 원본과 배열을 공유하지 않는다. 문자열 UTF-16은 여기서 거부한다.
                        copy[i] = row[i] is byte[] b ? (byte[])b.Clone() : row[i];
                        if (copy[i] is string s) CheckText(s, $"{t.Name}.{t.Columns[i]}", (m) => new InvalidOperationException(m));
                    }
                    rows.Add(copy);
                }
                sparse.Rows[t.Name] = rows;
            }

            foreach (var a in data.Runtime.Attributes)
            {
                string ctx = $"{AttributeTable}[Entity {a.EntityId}, Attribute {a.AttributeId}]";
                var value = ProjectActive(a, ctx);
                if (!sparse.Attributes.TryGetValue(a.EntityId, out var owned))
                    sparse.Attributes.Add(a.EntityId, owned = new Dictionary<int, SparseAttributeValue>());
                // 인덱서 대입으로 덮어쓰지 않는다.
                if (owned.ContainsKey(a.AttributeId)) throw new InvalidOperationException($"{ctx}: 중복 속성 키");
                owned.Add(a.AttributeId, value);
            }
            return sparse;
        }

        /// <summary>비활성 슬롯이 Canonical 규칙(0·null)인지 먼저 확인하고 활성 값 하나만 꺼낸다. 잘못된 슬롯을 조용히 버리지 않는다.</summary>
        static SparseAttributeValue ProjectActive(EntityAttribute a, string ctx)
        {
            InvalidOperationException Slot(string detail) => new InvalidOperationException($"{ctx}: {a.ValueType} 비활성 슬롯 위반 ({detail})");
            switch (a.ValueType)
            {
                case AttributeValueType.Integer:
                    if (a.RealValue != 0 || a.TextValue != null) throw Slot($"Real={a.RealValue}, Text={a.TextValue ?? "null"}");
                    return SparseAttributeValue.Integer(a.IntValue);
                case AttributeValueType.Real:
                    if (a.IntValue != 0 || a.TextValue != null) throw Slot($"Int={a.IntValue}, Text={a.TextValue ?? "null"}");
                    if (!double.IsFinite(a.RealValue)) throw new InvalidOperationException($"{ctx}: 유한한 실수가 아님 ({a.RealValue})");
                    return SparseAttributeValue.Real(a.RealValue);
                case AttributeValueType.Text:
                    if (a.IntValue != 0 || a.RealValue != 0) throw Slot($"Int={a.IntValue}, Real={a.RealValue}");
                    if (a.TextValue == null) throw new InvalidOperationException($"{ctx}: Text 활성 값 null");
                    return SparseAttributeValue.Text(CheckText(a.TextValue, ctx, m => new InvalidOperationException(m)));
                case AttributeValueType.Boolean:
                    if (a.IntValue != 0 && a.IntValue != 1) throw new InvalidOperationException($"{ctx}: Boolean 정수 슬롯 {a.IntValue} (0/1이어야 함)");
                    if (a.RealValue != 0 || a.TextValue != null) throw Slot($"Real={a.RealValue}, Text={a.TextValue ?? "null"}");
                    return SparseAttributeValue.Boolean(a.IntValue == 1);
                default:
                    throw new InvalidOperationException($"{ctx}: 정의되지 않은 타입 태그 {(int)a.ValueType}");
            }
        }

        // ---------------- Sparse → Canonical ----------------

        /// <summary>모델 목록·행·필드·가변 키·태그·값 타입을 검사하고 RelationalMapper.FromRows로 새 Canonical 상태를 만든 뒤 검증기로 다시 대조한다.</summary>
        public static CanonicalDataSet FromSparse(SparseDataSet sparse)
        {
            if (sparse == null) throw new ArgumentNullException(nameof(sparse));
            if (!Enum.IsDefined(typeof(DataComplexity), sparse.Complexity)) throw new FormatException($"정의되지 않은 Complexity {(int)sparse.Complexity}");
            if (sparse.Rows == null) throw new FormatException("기본 모델 행 목록 없음");
            if (sparse.Attributes == null) throw new FormatException("가변 속성 목록 없음");

            var expected = new HashSet<string>(BaseTableNames, StringComparer.Ordinal);
            var unexpected = sparse.Rows.Keys.Where(k => !expected.Contains(k)).ToList();
            if (unexpected.Count > 0) throw new FormatException($"예상 밖 모델 [{string.Join(", ", unexpected)}]");

            var rows = new Dictionary<string, List<object[]>>(StringComparer.Ordinal);
            foreach (var t in BaseTables)
            {
                if (!sparse.Rows.TryGetValue(t.Name, out var list)) throw new FormatException($"{t.Name}: 모델 행 목록 누락");
                if (list == null) throw new FormatException($"{t.Name}: 행 목록이 null");
                var converted = new List<object[]>(list.Count);
                for (int r = 0; r < list.Count; r++)
                    converted.Add(ConvertRow(t, list[r], r));
                rows[t.Name] = converted;
            }

            var entityIds = new HashSet<long>(rows["v2_entity_state"].Select(row => (long)row[0]));
            var attributeRows = new List<object[]>();
            foreach (var owner in sparse.Attributes)
            {
                if (owner.Key <= 0) throw new FormatException($"{AttributeTable}[Entity {owner.Key}]: Entity ID는 양수여야 함");
                if (owner.Value == null) throw new FormatException($"{AttributeTable}[Entity {owner.Key}]: 속성 목록이 null");
                if (owner.Value.Count > 0 && sparse.Complexity != DataComplexity.C3_High)
                    throw new FormatException($"{AttributeTable}[Entity {owner.Key}]: {sparse.Complexity}에는 가변 속성이 없어야 함");
                if (owner.Value.Count > 0 && !entityIds.Contains(owner.Key))
                    throw new FormatException($"{AttributeTable}[Entity {owner.Key}]: 소유 EntityState 없음 (고아 속성)");
                foreach (var attr in owner.Value)
                    attributeRows.Add(AttributeRow(owner.Key, attr.Key, attr.Value));
            }
            rows[AttributeTable] = attributeRows;

            CanonicalDataSet data;
            try { data = RelationalMapper.FromRows(sparse.Complexity, rows); }
            catch (FormatException) { throw; }
            catch (Exception ex) { throw new FormatException("Canonical 구성 실패: " + ex.Message, ex); }

            var issues = CanonicalStateValidator.Validate(data);
            if (issues.Count > 0) throw new FormatException($"복원 Canonical 검증 이슈 {issues.Count}건: " + string.Join("; ", issues.Take(5)));
            return data;
        }

        /// <summary>ToRows 형태의 기본 행을 타입 계약대로 검사하고 FromRows 형태(INTEGER→long, Boolean→0/1)로 새 배열에 옮긴다.</summary>
        static object[] ConvertRow(RelationalTable t, object[] row, int index)
        {
            string ctx = $"{t.Name}[{index}]";
            if (row == null) throw new FormatException($"{ctx}: 행이 null");
            if (row.Length != t.Columns.Length) throw new FormatException($"{ctx}: 열 {row.Length}개 (기대 {t.Columns.Length}개)");
            var result = new object[row.Length];
            for (int i = 0; i < row.Length; i++)
            {
                string col = $"{ctx}.{t.Columns[i]}";
                object v = row[i];
                var kind = KindOf(t.Columns[i]);
                if (v == null) throw new FormatException($"{col}: 필수 필드 null");
                FormatException Wrong() => new FormatException($"{col}: {kind} 계약과 다른 타입 {v.GetType().Name}");
                switch (kind)
                {
                    case Kind.I32: result[i] = v is int n ? (long)n : throw Wrong(); break;
                    case Kind.I64: result[i] = v is long l ? l : throw Wrong(); break;
                    case Kind.Bool: result[i] = v is bool b ? (b ? 1L : 0L) : throw Wrong(); break;
                    case Kind.Str: result[i] = v is string s ? CheckText(s, col, m => new FormatException(m)) : throw Wrong(); break;
                    case Kind.F32:
                        if (!(v is double d)) throw Wrong();
                        if (!double.IsFinite(d) || (double)(float)d != d) throw new FormatException($"{col}: Single로 정확히 표현되는 유한 실수가 아님 ({d:R})");
                        result[i] = d;
                        break;
                    case Kind.F64:
                        if (!(v is double e)) throw Wrong();
                        if (!double.IsFinite(e)) throw new FormatException($"{col}: 유한한 실수가 아님 ({e})");
                        result[i] = e;
                        break;
                    case Kind.Bin8:
                        if (!(v is byte[] bytes)) throw Wrong();
                        if (bytes.Length != 8) throw new FormatException($"{col}: 길이 {bytes.Length} (8바이트 little-endian이어야 함)");
                        result[i] = (byte[])bytes.Clone();
                        break;
                }
            }
            return result;
        }

        /// <summary>활성 값을 검사해 v2_entity_attribute의 FromRows 행으로 되돌린다. 비활성 숫자 슬롯은 0, 문자열 슬롯은 null.</summary>
        static object[] AttributeRow(int entityId, int attributeId, SparseAttributeValue v)
        {
            string ctx = $"{AttributeTable}[Entity {entityId}, Attribute {attributeId}]";
            if (attributeId <= 0) throw new FormatException($"{ctx}: Attribute ID는 양수여야 함");
            if (v == null) throw new FormatException($"{ctx}: 값 항목이 null");
            if (!Enum.IsDefined(typeof(AttributeValueType), v.ValueType)) throw new FormatException($"{ctx}: 정의되지 않은 타입 태그 {(int)v.ValueType}");
            if (v.Value == null) throw new FormatException($"{ctx}: {v.ValueType} 활성 값이 null");
            FormatException Wrong() => new FormatException($"{ctx}: {v.ValueType} 태그와 다른 활성 값 타입 {v.Value.GetType().Name}");

            long intValue = 0;
            double realValue = 0d;
            string textValue = null;
            switch (v.ValueType)
            {
                case AttributeValueType.Integer: intValue = v.Value is long l ? l : throw Wrong(); break;
                case AttributeValueType.Boolean: intValue = v.Value is bool b ? (b ? 1L : 0L) : throw Wrong(); break;
                case AttributeValueType.Real:
                    realValue = v.Value is double d ? d : throw Wrong();
                    if (!double.IsFinite(realValue)) throw new FormatException($"{ctx}: 유한한 실수가 아님 ({realValue})");
                    break;
                case AttributeValueType.Text: textValue = v.Value is string s ? CheckText(s, ctx, m => new FormatException(m)) : throw Wrong(); break;
            }
            return new object[] { (long)entityId, (long)attributeId, (long)(int)v.ValueType, intValue, realValue, textValue };
        }

        static string CheckText(string s, string ctx, Func<string, Exception> error)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
                if (char.IsSurrogate(s[i])) throw error($"{ctx}: 고립 UTF-16 surrogate (U+{(int)s[i]:X4}, 위치 {i})");
            }
            return s;
        }
    }
}
