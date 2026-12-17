using System;
using System.Collections.Generic;
using System.Linq;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// LiteDB × Relational 매핑 (StorageSchemaVersion 1). RelationalMapper의 테이블·컬럼·ToRows/FromRows를 그대로 쓰고,
    /// 여기서는 관계형 행 ↔ 평면 BSON 문서와 _id 규칙만 다룬다.
    /// 단일 키는 Int32 _id, 복합 키는 DocumentMapper.CompositeId의 String _id이며 키 구성 필드도 별도로 저장한다.
    /// </summary>
    public static class LiteDbRelationalMapper
    {
        public const string EquipmentCollection = "v2_equipment_state";
        public const string EquipmentIndexName = "uq_instance_id";
        public const string EquipmentIndexExpression = "$.instance_id";

        enum Kind { I32, I64, F64, Bool, Str, StrOrNull, Bin8 }

        /// <summary>RelationalMapper 컬럼 타입 계약. 나열하지 않은 컬럼은 Int32.</summary>
        static readonly Dictionary<string, Kind> ColumnKinds = new Dictionary<string, Kind>(StringComparer.Ordinal)
        {
            ["current_tick"] = Kind.I64,
            ["int_value"] = Kind.I64,
            ["is_alive"] = Kind.Bool,
            ["pos_x"] = Kind.F64, ["pos_y"] = Kind.F64, ["pos_z"] = Kind.F64,
            ["real_value"] = Kind.F64,
            ["name"] = Kind.Str,
            ["text_value"] = Kind.StrOrNull,
            ["random_state"] = Kind.Bin8,
        };

        static Kind KindOf(string column) => ColumnKinds.TryGetValue(column, out var k) ? k : Kind.I32;

        /// <summary>모델 테이블 23개 (RelationalMapper.DataTables와 같은 순서).</summary>
        public static IReadOnlyList<RelationalTable> Tables => RelationalMapper.DataTables;

        /// <summary>헤더 + 모델 23개 컬렉션.</summary>
        public static IEnumerable<string> AllCollections
        {
            get
            {
                yield return DocumentMapper.ArtifactMetaCollection;
                foreach (var t in Tables) yield return t.Name;
            }
        }

        /// <summary>PK 구성 필드. RelationalTable.OrderBy가 PK 순서와 같다.</summary>
        public static string[] KeyColumns(RelationalTable t) => t.OrderBy.Split(new[] { ", " }, StringSplitOptions.None);

        static int[] KeyIndexes(RelationalTable t) => KeyColumns(t).Select(k =>
        {
            int i = Array.IndexOf(t.Columns, k);
            if (i < 0) throw new InvalidOperationException($"{t.Name}: 키 컬럼 {k} 없음");
            return i;
        }).ToArray();

        // ---------------- 행 → BSON ----------------

        /// <summary>Canonical 상태의 한 테이블을 평면 BSON 문서 목록으로 바꾼다. 타입 계약 밖 값·고립 surrogate는 예외.</summary>
        public static List<BsonDocument> ToDocuments(CanonicalDataSet data, RelationalTable table) =>
            DocumentsFromRows(table, RelationalMapper.ToRows(data, table));

        internal static List<BsonDocument> DocumentsFromRows(RelationalTable table, IEnumerable<object[]> rows)
        {
            var keys = KeyIndexes(table);
            var docs = new List<BsonDocument>();
            foreach (var row in rows)
            {
                if (row.Length != table.Columns.Length) throw new InvalidOperationException($"{table.Name}: 행 값 {row.Length}개 ≠ 컬럼 {table.Columns.Length}개");
                var doc = new BsonDocument();
                var parts = new int[keys.Length];
                for (int k = 0; k < keys.Length; k++)
                    parts[k] = row[keys[k]] is int v ? v : throw new InvalidOperationException($"{table.Name}.{table.Columns[keys[k]]}: 키가 Int32가 아님");
                doc["_id"] = MakeId(parts, table.Name, (m, inner) => new InvalidOperationException(m, inner));
                for (int i = 0; i < row.Length; i++)
                    doc[table.Columns[i]] = ToBson(row[i], KindOf(table.Columns[i]), $"{table.Name}.{table.Columns[i]}");
                docs.Add(doc);
            }
            return docs;
        }

        static BsonValue MakeId(int[] parts, string table, Func<string, Exception, Exception> error)
        {
            foreach (var p in parts)
                if (p <= 0) throw error($"{table}: 키 구성 ID는 양수여야 함 ({p})", null);
            return parts.Length == 1 ? new BsonValue(parts[0]) : new BsonValue(DocumentMapper.CompositeId(parts));
        }

        static BsonValue ToBson(object v, Kind kind, string ctx)
        {
            InvalidOperationException Wrong() => new InvalidOperationException($"{ctx}: {kind} 계약과 다른 값 ({v?.GetType().Name ?? "null"})");
            switch (kind)
            {
                case Kind.I32: return v is int i ? new BsonValue(i) : throw Wrong();
                case Kind.I64: return v is long l ? new BsonValue(l) : throw Wrong();
                case Kind.F64:
                    if (!(v is double d)) throw Wrong();
                    if (!double.IsFinite(d)) throw new InvalidOperationException($"{ctx}: 유한한 실수가 아님 ({d})");
                    return new BsonValue(d);
                case Kind.Bool: return v is bool b ? new BsonValue(b) : throw Wrong();
                case Kind.Str: return v is string s ? new BsonValue(CheckText(s, ctx)) : throw Wrong();
                case Kind.StrOrNull:
                    if (v == null) return BsonValue.Null;
                    return v is string t ? new BsonValue(CheckText(t, ctx)) : throw Wrong();
                case Kind.Bin8:
                    if (!(v is byte[] bytes) || bytes.Length != 8) throw Wrong();
                    return new BsonValue(bytes);
                default: throw Wrong();
            }
        }

        /// <summary>LiteDB는 문자열을 UTF-8로 저장하며 고립 surrogate를 치환하므로 쓰기·읽기에서 거부한다.</summary>
        static string CheckText(string s, string ctx)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
                if (char.IsSurrogate(s[i])) throw new FormatException($"{ctx}: 고립 UTF-16 surrogate (U+{(int)s[i]:X4})");
            }
            return s;
        }

        // ---------------- BSON → 행 ----------------

        /// <summary>
        /// 읽은 BSON 문서를 SQLite 읽기 형태 행(INTEGER→long, Boolean→long 0/1, REAL→double, TEXT→string, BLOB→byte[])으로 바꾼다.
        /// 필드 집합·BSON 타입을 확인하고 키 필드로 _id를 다시 계산해 타입·값을 Ordinal로 대조한다.
        /// </summary>
        public static List<object[]> ToRows(RelationalTable table, IReadOnlyList<BsonDocument> docs)
        {
            var keys = KeyIndexes(table);
            var expectedFields = new HashSet<string>(table.Columns, StringComparer.Ordinal) { "_id" };
            var rows = new List<object[]>(docs.Count);
            foreach (var doc in docs)
            {
                string ctx = doc.TryGetValue("_id", out var rawId) ? $"{table.Name}[{rawId}]" : table.Name;
                var extra = doc.Keys.Where(k => !expectedFields.Contains(k)).ToList();
                if (extra.Count > 0) throw new FormatException($"{ctx}: 계약에 없는 필드 [{string.Join(", ", extra)}]");
                var row = new object[table.Columns.Length];
                for (int i = 0; i < table.Columns.Length; i++)
                {
                    string col = table.Columns[i];
                    if (!doc.TryGetValue(col, out var v) || v == null) throw new FormatException($"{ctx}.{col}: 필수 필드 누락");
                    row[i] = FromBson(v, KindOf(col), $"{ctx}.{col}");
                }
                if (rawId == null) throw new FormatException($"{ctx}._id: 필드 누락");
                var parts = keys.Select(k => (int)(long)row[k]).ToArray();
                var expected = MakeId(parts, table.Name, (m, inner) => new FormatException(m, inner));
                if (rawId.Type != expected.Type || (expected.IsInt32 ? rawId.AsInt32 != expected.AsInt32 : !string.Equals(rawId.AsString, expected.AsString, StringComparison.Ordinal)))
                    throw new FormatException($"{ctx}: _id({rawId.Type} {rawId})가 키 필드로 계산한 {expected.Type} {expected}와 다름");
                rows.Add(row);
            }
            return rows;
        }

        static object FromBson(BsonValue v, Kind kind, string ctx)
        {
            FormatException Wrong() => new FormatException($"{ctx}: {kind} 계약과 다른 BSON 타입 ({v.Type})");
            switch (kind)
            {
                case Kind.I32: return v.Type == BsonType.Int32 ? (object)(long)v.AsInt32 : throw Wrong();
                case Kind.I64: return v.Type == BsonType.Int64 ? (object)v.AsInt64 : throw Wrong();
                case Kind.F64:
                    if (v.Type != BsonType.Double) throw Wrong();
                    if (!double.IsFinite(v.AsDouble)) throw new FormatException($"{ctx}: 유한한 실수가 아님 ({v.AsDouble})");
                    return v.AsDouble;
                case Kind.Bool: return v.Type == BsonType.Boolean ? (object)(v.AsBoolean ? 1L : 0L) : throw Wrong();
                case Kind.Str: return v.Type == BsonType.String ? CheckText(v.AsString, ctx) : throw Wrong();
                case Kind.StrOrNull:
                    if (v.Type == BsonType.Null) return null;
                    return v.Type == BsonType.String ? CheckText(v.AsString, ctx) : throw Wrong();
                case Kind.Bin8:
                    if (v.Type != BsonType.Binary) throw Wrong();
                    var bytes = v.AsBinary;
                    if (bytes.Length != 8) throw new FormatException($"{ctx}: Binary 길이 {bytes.Length} (8이어야 함)");
                    return bytes;
                default: throw Wrong();
            }
        }

        /// <summary>실제 문서에서 23개 모델 행을 만들어 RelationalMapper.FromRows로 Canonical 상태를 복원한다.</summary>
        public static CanonicalDataSet FromDocuments(DataComplexity complexity, IReadOnlyDictionary<string, List<BsonDocument>> docs)
        {
            var rows = new Dictionary<string, List<object[]>>(StringComparer.Ordinal);
            foreach (var t in Tables)
            {
                if (!docs.TryGetValue(t.Name, out var list) || list == null) throw new FormatException($"컬렉션 {t.Name} 없음");
                rows[t.Name] = ToRows(t, list);
            }
            return RelationalMapper.FromRows(complexity, rows);
        }
    }
}
