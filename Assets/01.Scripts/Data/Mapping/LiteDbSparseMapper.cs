using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// LiteDB × Sparse 매핑 (StorageSchemaVersion 1).
    /// 기본 22개 모델은 LiteDB Relational과 같은 평면 문서이고, v2_entity_state 문서에만 필수 attributes 하위 Document를 둔다.
    /// attributes는 "a_" + D10 Attribute ID → BSON Int64/Double/String/Boolean 값이다. v2_entity_attribute 컬렉션은 없다.
    /// </summary>
    public static class LiteDbSparseMapper
    {
        public const string EntityCollection = "v2_entity_state";
        public const string AttributesField = "attributes";
        const string KeyPrefix = "a_";

        /// <summary>헤더 + 기본 22개 컬렉션 (쓰기 순서). 가변 속성 컬렉션은 포함하지 않는다.</summary>
        public static IEnumerable<string> AllCollections =>
            new[] { DocumentMapper.ArtifactMetaCollection }.Concat(SparseMapper.BaseTableNames);

        static RelationalTable Table(string name) => LiteDbRelationalMapper.Tables.Single(t => t.Name == name);

        public static string AttributeKey(int attributeId) =>
            attributeId > 0 ? KeyPrefix + attributeId.ToString("D10", CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(nameof(attributeId), attributeId, "양수여야 함");

        /// <summary>"a_" + ASCII 숫자 10자리, 양의 Int32, 다시 직렬화한 이름과 Ordinal 일치. 대소문자 별칭·부호·공백·유니코드 숫자·0·범위 초과를 거부한다.</summary>
        public static int ParseAttributeKey(string name, string ctx)
        {
            FormatException Bad(string why) => new FormatException($"{ctx}: 속성 키 '{name}' {why}");
            if (name == null || name.Length != KeyPrefix.Length + 10 || !name.StartsWith(KeyPrefix, StringComparison.Ordinal)) throw Bad("표기가 a_ + 10자리가 아님");
            long id = 0;
            for (int i = KeyPrefix.Length; i < name.Length; i++)
            {
                char ch = name[i];
                if (ch < '0' || ch > '9') throw Bad("에 ASCII 숫자가 아닌 문자");
                id = id * 10 + (ch - '0');
            }
            if (id < 1 || id > int.MaxValue) throw Bad("가 양의 Int32 범위 밖");
            if (!string.Equals(AttributeKey((int)id), name, StringComparison.Ordinal)) throw Bad("재직렬화 이름과 다름");
            return (int)id;
        }

        // ---------------- Canonical → 문서 ----------------

        /// <summary>SparseMapper로 원본·가변 값을 검증한 뒤 기본 평면 문서와 Entity별 attributes를 만든다. 파일을 만들기 전에 호출한다.</summary>
        public static List<(string Name, List<BsonDocument> Docs)> ToDocuments(CanonicalDataSet data)
        {
            var sparse = SparseMapper.ToSparse(data);
            var result = new List<(string, List<BsonDocument>)>();
            int placed = 0;
            foreach (var name in SparseMapper.BaseTableNames)
            {
                var docs = LiteDbRelationalMapper.DocumentsFromRows(Table(name), sparse.Rows[name]);
                if (name == EntityCollection)
                    foreach (var doc in docs)
                    {
                        var attributes = new BsonDocument();
                        if (sparse.Attributes.TryGetValue(doc["entity_id"].AsInt32, out var owned))
                            foreach (var kv in owned.OrderBy(a => a.Key))
                            {
                                attributes.Add(AttributeKey(kv.Key), ToBson(kv.Value, $"{EntityCollection}[{doc["_id"]}].{AttributesField}.{AttributeKey(kv.Key)}"));
                                placed++;
                            }
                        doc.Add(AttributesField, attributes);
                    }
                result.Add((name, docs));
            }
            if (placed != sparse.AttributeCount) throw new InvalidOperationException($"가변 속성 {sparse.AttributeCount}건 중 {placed}건만 Entity 문서에 배치됨");
            return result;
        }

        static BsonValue ToBson(SparseAttributeValue v, string ctx)
        {
            switch (v.ValueType)
            {
                case AttributeValueType.Integer: return new BsonValue((long)v.Value);
                case AttributeValueType.Real: return new BsonValue((double)v.Value);
                case AttributeValueType.Text: return new BsonValue((string)v.Value);
                case AttributeValueType.Boolean: return new BsonValue((bool)v.Value);
                default: throw new InvalidOperationException($"{ctx}: 정의되지 않은 타입 태그 {(int)v.ValueType}");
            }
        }

        // ---------------- 문서 → Canonical ----------------

        /// <summary>
        /// 실제 문서에서 기본 22개 행과 Entity별 attributes를 읽어 새 SparseDataSet을 만들고 SparseMapper.FromSparse로 Canonical을 복원한다.
        /// 평면부는 LiteDbRelationalMapper.ToRows가 필드 집합·BSON 타입·_id를 검사하고, 정수 열은 SparseMapper 열 계약(int/long/bool)으로 되돌린다.
        /// </summary>
        public static CanonicalDataSet FromDocuments(DataComplexity complexity, IReadOnlyDictionary<string, List<BsonDocument>> docs)
        {
            var sparse = new SparseDataSet { Complexity = complexity };
            foreach (var name in SparseMapper.BaseTableNames)
            {
                if (!docs.TryGetValue(name, out var list) || list == null) throw new FormatException($"컬렉션 {name} 없음");
                var table = Table(name);
                List<BsonDocument> attributes = null;
                if (name == EntityCollection) (list, attributes) = SplitAttributes(list);

                var rows = LiteDbRelationalMapper.ToRows(table, list);
                for (int r = 0; r < rows.Count; r++)
                for (int i = 0; i < rows[r].Length; i++)
                    if (rows[r][i] is long v)
                        rows[r][i] = SparseMapper.FromSqliteInteger(table.Columns[i], v, $"{name}[{list[r]["_id"]}].{table.Columns[i]}");
                sparse.Rows[name] = rows;

                if (attributes != null)
                {
                    int idColumn = Array.IndexOf(table.Columns, "entity_id");
                    for (int r = 0; r < rows.Count; r++)
                        AddAttributes(sparse, (int)rows[r][idColumn], attributes[r]);
                }
            }
            return SparseMapper.FromSparse(sparse);
        }

        /// <summary>Entity 문서마다 정확한 이름의 attributes Document를 꺼내고, 그 필드만 뺀 평면 사본을 돌려준다.</summary>
        static (List<BsonDocument> Flat, List<BsonDocument> Attributes) SplitAttributes(List<BsonDocument> entities)
        {
            var flat = new List<BsonDocument>(entities.Count);
            var attrs = new List<BsonDocument>(entities.Count);
            foreach (var doc in entities)
            {
                string ctx = $"{EntityCollection}[{(doc.TryGetValue("_id", out var id) ? id.ToString() : "?")}]";
                // BsonDocument 키 조회는 대소문자를 무시하므로 실제 키 이름을 Ordinal로 찾는다.
                if (!doc.Keys.Any(k => string.Equals(k, AttributesField, StringComparison.Ordinal)))
                    throw new FormatException($"{ctx}.{AttributesField}: 필수 필드 누락");
                var value = doc[AttributesField];
                if (value == null || value.Type != BsonType.Document) throw new FormatException($"{ctx}.{AttributesField}: Document가 아님 ({value?.Type.ToString() ?? "null"})");
                var copy = new BsonDocument();
                foreach (var kv in doc)
                    if (!string.Equals(kv.Key, AttributesField, StringComparison.Ordinal)) copy.Add(kv.Key, kv.Value);
                flat.Add(copy);
                attrs.Add(value.AsDocument);
            }
            return (flat, attrs);
        }

        /// <summary>실제 BSON 타입으로 값을 구분한다. Int64·유한 Double·String·Boolean만 허용하고 중복 키는 덮어쓰지 않고 거부한다.</summary>
        static void AddAttributes(SparseDataSet sparse, int entityId, BsonDocument attributes)
        {
            if (attributes.Count == 0) return;
            if (sparse.Attributes.ContainsKey(entityId)) throw new FormatException($"{EntityCollection}[{entityId}].{AttributesField}: 같은 Entity의 속성 문서 중복");
            var owned = new Dictionary<int, SparseAttributeValue>();
            foreach (var kv in attributes)
            {
                string ctx = $"{EntityCollection}[{entityId}].{AttributesField}.{kv.Key}";
                int attributeId = ParseAttributeKey(kv.Key, ctx);
                var v = kv.Value;
                SparseAttributeValue value;
                switch (v?.Type)
                {
                    case BsonType.Int64: value = SparseAttributeValue.Integer(v.AsInt64); break;
                    case BsonType.Double:
                        if (!double.IsFinite(v.AsDouble)) throw new FormatException($"{ctx}: 유한한 실수가 아님 ({v.AsDouble})");
                        value = SparseAttributeValue.Real(v.AsDouble);
                        break;
                    case BsonType.String: value = SparseAttributeValue.Text(v.AsString); break;
                    case BsonType.Boolean: value = SparseAttributeValue.Boolean(v.AsBoolean); break;
                    default: throw new FormatException($"{ctx}: 허용하지 않는 BSON 타입 {v?.Type.ToString() ?? "null"} (Int64·Double·String·Boolean만)");
                }
                if (owned.ContainsKey(attributeId)) throw new FormatException($"{ctx}: 중복 속성 키");
                owned.Add(attributeId, value);
            }
            sparse.Attributes.Add(entityId, owned);
        }
    }
}
