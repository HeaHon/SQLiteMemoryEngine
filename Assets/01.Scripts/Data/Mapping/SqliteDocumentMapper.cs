using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LiteDB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using JsonWriter = Newtonsoft.Json.JsonWriter;
using SQLite;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// SQLite × Document 물리 스키마 (StorageSchemaVersion 1)와 JSON 변환.
    /// Canonical ↔ 문서 필드·소유권 매핑은 <see cref="DocumentMapper"/>의 BSON 문서를 그대로 쓰고,
    /// 여기서는 BSON 문서 ↔ JSON TEXT만 필드 계약(타입·필수 키·추가 키 금지)에 따라 변환한다.
    /// </summary>
    public static class SqliteDocumentMapper
    {
        public const string PayloadColumn = "payload";

        // ---------------- 필드 계약 ----------------

        enum Kind { I32, I64, F64, Bool, Str, StrOrNull, IdInt, IdText, Obj, ObjOrNull, Arr }

        sealed class Field
        {
            public readonly string Name;
            public readonly Kind Kind;
            public readonly Field[] Child;
            public Field(string name, Kind kind, Field[] child) { Name = name; Kind = kind; Child = child; }
        }

        static Field F(string name, Kind kind = Kind.I32, Field[] child = null) => new Field(name, kind, child);

        static readonly Field IntId = F("_id", Kind.IdInt), TextId = F("_id", Kind.IdText), Name = F("name", Kind.Str);

        /// <summary>DocumentMapper.ToDocuments가 만드는 문서와 같은 필드·타입. 표시가 없는 필드는 Int32.</summary>
        static readonly Dictionary<string, Field[]> Schemas = new Dictionary<string, Field[]>(StringComparer.Ordinal)
        {
            ["v2_character_definition"] = new[] { IntId, Name, F("entity_type"), F("base_hp"), F("base_mp"), F("base_attack"), F("base_defense") },
            ["v2_item_definition"] = new[] { IntId, Name, F("item_type"), F("rarity"), F("price"), F("required_level"), F("base_attack"), F("base_defense") },
            ["v2_zone_definition"] = new[] { IntId, Name, F("zone_type"), F("recommended_level") },
            ["v2_item_tag"] = new[] { TextId, F("item_id"), F("tag_id") },
            ["v2_status_definition"] = new[] { IntId, F("status_type"), F("max_stacks"), F("default_duration") },
            ["v2_effect_definition"] = new[] { IntId, F("effect_type"), F("value") },
            ["v2_item_effect_link"] = new[] { TextId, F("item_id"), F("effect_id") },
            ["v2_skill_definition"] = new[] { IntId, Name, F("mp_cost"), F("cooldown"), F("target_type") },
            ["v2_skill_effect_link"] = new[] { TextId, F("skill_id"), F("effect_id") },
            ["v2_quest_definition"] = new[] { IntId, Name, F("quest_type"), F("required_progress") },
            ["v2_quest_reward"] = new[] { TextId, F("quest_id"), F("item_id"), F("quantity") },
            ["v2_loot_table_entry"] = new[] { TextId, F("loot_table_id"), F("item_id"), F("weight") },
            [DocumentMapper.EntitiesCollection] = new[]
            {
                IntId, F("definition_id"), F("entity_type"), F("level"),
                F("stats", Kind.Obj, new[] { F("current_hp"), F("max_hp"), F("current_mp"), F("max_mp"), F("attack"), F("defense"), F("is_alive", Kind.Bool) }),
                F("transform", Kind.ObjOrNull, new[] { F("zone_id"), F("pos_x", Kind.F64), F("pos_y", Kind.F64), F("pos_z", Kind.F64) }),
                F("inventory", Kind.Arr, new[] { F("instance_id"), F("item_id"), F("quantity"), F("durability") }),
                F("equipment", Kind.Arr, new[] { F("slot_type"), F("instance_id") }),
                F("statuses", Kind.Arr, new[] { F("instance_id"), F("status_id"), F("stacks"), F("remaining_ticks") }),
                F("skills", Kind.Arr, new[] { F("skill_id"), F("remaining_cooldown") }),
                F("quests", Kind.Arr, new[] { F("quest_id"), F("progress"), F("state") }),
                F("relations", Kind.Arr, new[] { F("target_id"), F("relation_type") }),
                F("party_memberships", Kind.Arr, new[] { F("party_id"), F("role") }),
                F("attributes", Kind.Arr, new[] { F("attribute_id"), F("value_type"), F("int_value", Kind.I64), F("real_value", Kind.F64), F("text_value", Kind.StrOrNull) }),
            },
        };

        // ---------------- 물리 스키마 ----------------

        public static readonly RelationalTable WorldTable = RelationalMapper.DataTables.Single(t => t.Name == DocumentMapper.WorldCollection);

        static readonly Dictionary<string, string> PayloadChecks = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Master 12 + Entity. JSON 테이블당 SQL 키 하나와 payload TEXT 하나.</summary>
        public static readonly RelationalTable[] DocumentTables =
            DocumentMapper.MasterCollections.Concat(new[] { DocumentMapper.EntitiesCollection }).Select(DocumentTable).ToArray();

        /// <summary>헤더 + Master 12 + Entity + WorldState (물리 테이블 15개).</summary>
        public static IEnumerable<RelationalTable> AllTables
        {
            get
            {
                yield return RelationalMapper.ArtifactMeta;
                foreach (var t in DocumentTables) yield return t;
                yield return WorldTable;
            }
        }

        public static bool IsTextKey(string table) => Schemas[table][0].Kind == Kind.IdText;

        public static string KeyColumn(string table) => table == DocumentMapper.EntitiesCollection ? "entity_id" : "document_id";

        /// <summary>DDL의 CHECK 식. 재개방 시 같은 식을 다시 평가한다. 누락 키(SQL NULL)가 통과하지 않도록 IS로 비교한다.</summary>
        public static string PayloadCheck(string table) => PayloadChecks[table];

        static RelationalTable DocumentTable(string name)
        {
            bool text = IsTextKey(name);
            string key = KeyColumn(name);
            string check = $"CASE WHEN json_valid({PayloadColumn}) THEN json_type({PayloadColumn}) IS 'object' " +
                           $"AND json_type({PayloadColumn}, '$._id') IS '{(text ? "text" : "integer")}' " +
                           $"AND json_extract({PayloadColumn}, '$._id') IS {key} ELSE 0 END";
            PayloadChecks[name] = check;
            // 한 줄 DDL: 소스 줄바꿈 형식과 무관하게 sqlite_master.sql과 정확히 대조한다.
            string ddl = $"CREATE TABLE {name} ({key} {(text ? "TEXT" : "INTEGER")} NOT NULL PRIMARY KEY, " +
                         $"{PayloadColumn} TEXT NOT NULL CHECK ({check})) STRICT";
            return new RelationalTable(name, new[] { key, PayloadColumn }, key, ddl);
        }

        /// <summary>
        /// 현재 연결이 로드한 SQLite의 JSON 함수 동작을 확인하고 sqlite_version()을 돌려준다. 함수가 없거나 결과가 다르면 예외.
        /// </summary>
        public static string ProbeJsonSupport(SQLiteConnection db)
        {
            string version = "?";
            try
            {
                version = db.ExecuteScalar<string>("SELECT sqlite_version()");
                var failures = new List<string>();
                if (db.ExecuteScalar<long>("SELECT json_valid('{\"a\":[1,2]}')") != 1) failures.Add("json_valid(정상)");
                if (db.ExecuteScalar<long>("SELECT json_valid('{a:1}')") != 0) failures.Add("json_valid(JSON5 거부)");
                if (db.ExecuteScalar<string>("SELECT json_type('{\"a\":true}', '$.a')") != "true") failures.Add("json_type(true)");
                if (db.ExecuteScalar<string>("SELECT json_type('{\"a\":null}', '$.a')") != "null") failures.Add("json_type(null)");
                if (db.ExecuteScalar<long>("SELECT json_type('{}', '$.a') IS NULL") != 1) failures.Add("json_type(누락)");
                if (db.ExecuteScalar<long>("SELECT json_extract('{\"a\":[1,9223372036854775807]}', '$.a[1]')") != long.MaxValue) failures.Add("json_extract(Int64)");
                if (db.ExecuteScalar<long>("SELECT count(*) FROM json_each('[1,2,3]')") != 3) failures.Add("json_each");
                if (failures.Count > 0) throw new InvalidOperationException($"SQLite {version}: JSON 함수 결과 불일치 [{string.Join(", ", failures)}]");
            }
            catch (SQLiteException ex)
            {
                throw new InvalidOperationException($"SQLite {version}: JSON 함수 사용 불가 — {ex.Message}", ex);
            }
            return version;
        }

        /// <summary>sqlite_master의 테이블 정의가 v1 DDL과 정확히 같은지 확인한다 (STRICT·PK·CHECK 제거나 추가 객체 거부).</summary>
        public static void VerifySchema(SQLiteConnection db)
        {
            var expected = AllTables.ToDictionary(t => t.Name, t => Normalize(t.Ddl), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in SqliteV2FormatBuilder.Query(db, "SELECT type, name, sql FROM sqlite_master"))
            {
                string type = row[0] as string, name = row[1] as string, sql = row[2] as string;
                if (type == "index" && name != null && name.StartsWith("sqlite_autoindex_", StringComparison.Ordinal) && sql == null) continue;
                if (type != "table" || name == null || !expected.TryGetValue(name, out var ddl))
                    throw new FormatException($"예상 밖 스키마 객체: {type} {name}");
                if (Normalize(sql) != ddl) throw new FormatException($"{name}: 테이블 정의가 StorageSchemaVersion 1과 다름 (타입·키·STRICT·CHECK)");
                seen.Add(name);
            }
            var missing = expected.Keys.Where(n => !seen.Contains(n)).ToList();
            if (missing.Count > 0) throw new FormatException($"테이블 누락: [{string.Join(", ", missing)}]");
        }

        static string Normalize(string sql) => sql?.Replace("\r\n", "\n");

        // ---------------- BSON 문서 → 행 ----------------

        /// <summary>DocumentMapper 문서를 JSON 테이블 행 { 키, payload }로 바꾼다. 파일을 열기 전에 모든 값을 검사한다.</summary>
        public static Dictionary<string, List<object[]>> ToRows(IReadOnlyDictionary<string, List<BsonDocument>> docs)
        {
            var result = new Dictionary<string, List<object[]>>(StringComparer.Ordinal);
            foreach (var t in DocumentTables)
            {
                var rows = new List<object[]>();
                if (docs.TryGetValue(t.Name, out var list) && list != null)
                    foreach (var d in list)
                    {
                        string json = ToJson(d, t.Name);
                        object key = IsTextKey(t.Name) ? (object)d["_id"].AsString : d["_id"].AsInt32;
                        rows.Add(new[] { key, json });
                    }
                result[t.Name] = rows;
            }
            return result;
        }

        public static string ToJson(BsonDocument doc, string table)
        {
            if (!Schemas.TryGetValue(table, out var schema)) throw new ArgumentException($"JSON 테이블이 아님: {table}");
            var sb = new StringBuilder();
            using (var sw = new StringWriter(sb, CultureInfo.InvariantCulture))
            using (var w = new JsonTextWriter(sw) { Formatting = Formatting.None, Culture = CultureInfo.InvariantCulture })
                WriteObject(w, doc, schema, table);
            return sb.ToString();
        }

        static void WriteObject(JsonWriter w, BsonDocument d, Field[] schema, string ctx)
        {
            if (d == null) throw new InvalidOperationException($"{ctx}: 문서 없음");
            if (d.Count != schema.Length || schema.Any(f => !d.ContainsKey(f.Name)))
                throw new InvalidOperationException($"{ctx}: 문서 필드 [{string.Join(", ", d.Keys)}]가 계약과 다름");
            w.WriteStartObject();
            foreach (var f in schema)
            {
                w.WritePropertyName(f.Name);
                WriteValue(w, d[f.Name], f, $"{ctx}.{f.Name}");
            }
            w.WriteEndObject();
        }

        static void WriteValue(JsonWriter w, BsonValue v, Field f, string ctx)
        {
            BsonValue Expect(BsonType type) => v != null && v.Type == type ? v : throw new InvalidOperationException($"{ctx}: {type}이 아님 ({v?.Type})");
            switch (f.Kind)
            {
                case Kind.I32:
                case Kind.IdInt: w.WriteValue(Expect(BsonType.Int32).AsInt32); break;
                case Kind.I64: w.WriteValue(Expect(BsonType.Int64).AsInt64); break;
                case Kind.F64: w.WriteRawValue(FormatDouble(Expect(BsonType.Double).AsDouble, ctx)); break;
                case Kind.Bool: w.WriteValue(Expect(BsonType.Boolean).AsBoolean); break;
                case Kind.Str:
                case Kind.IdText: w.WriteValue(CheckText(Expect(BsonType.String).AsString, ctx)); break;
                case Kind.StrOrNull:
                    if (v != null && v.IsNull) w.WriteNull();
                    else w.WriteValue(CheckText(Expect(BsonType.String).AsString, ctx));
                    break;
                case Kind.Obj: WriteObject(w, Expect(BsonType.Document).AsDocument, f.Child, ctx); break;
                case Kind.ObjOrNull:
                    if (v != null && v.IsNull) w.WriteNull();
                    else WriteObject(w, Expect(BsonType.Document).AsDocument, f.Child, ctx);
                    break;
                case Kind.Arr:
                    var arr = Expect(BsonType.Array).AsArray;
                    w.WriteStartArray();
                    for (int i = 0; i < arr.Count; i++)
                    {
                        if (arr[i] == null || arr[i].Type != BsonType.Document) throw new InvalidOperationException($"{ctx}[{i}]: Document가 아님");
                        WriteObject(w, arr[i].AsDocument, f.Child, $"{ctx}[{i}]");
                    }
                    w.WriteEndArray();
                    break;
            }
        }

        /// <summary>유한 Double의 왕복 가능한 문화권 독립 표기. 정수 모양이면 ".0"을 붙여 JSON 실수 토큰으로 유지한다.</summary>
        static string FormatDouble(double v, string ctx)
        {
            if (!double.IsFinite(v)) throw new InvalidOperationException($"{ctx}: 유한한 실수가 아님 ({v})");
            string s = v.ToString("R", CultureInfo.InvariantCulture);
            if (double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture) != v) s = v.ToString("G17", CultureInfo.InvariantCulture);
            if (s.IndexOfAny(new[] { '.', 'E', 'e' }) < 0) s += ".0";
            return s;
        }

        /// <summary>고립 UTF-16 surrogate는 UTF-8 변환에서 자동 치환되므로 쓰기·읽기 모두에서 거부한다.</summary>
        static string CheckText(string s, string ctx)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { i++; continue; }
                if (char.IsSurrogate(c)) throw new FormatException($"{ctx}: 고립 UTF-16 surrogate (U+{(int)c:X4}, 위치 {i})");
            }
            return s;
        }

        // ---------------- 행 → BSON 문서 ----------------

        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// SELECT 키, CAST(payload AS BLOB) 결과를 문서로 바꾼다. SQL 키 타입, JSON 토큰 타입, 필수·추가 키, SQL 키 = _id를 확인한다.
        /// </summary>
        public static List<BsonDocument> FromRows(string table, IReadOnlyList<object[]> rows)
        {
            bool text = IsTextKey(table);
            var result = new List<BsonDocument>(rows.Count);
            foreach (var r in rows)
            {
                if (r.Length != 2) throw new FormatException($"{table}: 행 열 수 {r.Length}");
                if (text ? !(r[0] is string) : !(r[0] is long)) throw new FormatException($"{table}: SQL 키 타입 오류 ({r[0]?.GetType().Name ?? "NULL"})");
                string ctx = $"{table}[{r[0]}]";
                if (!(r[1] is byte[] bytes)) throw new FormatException($"{ctx}.payload: 값 없음");
                var doc = FromJson(bytes, table, ctx);
                bool same = text ? doc["_id"].AsString == (string)r[0] : doc["_id"].AsInt32 == (long)r[0];
                if (!same) throw new FormatException($"{ctx}: SQL 키와 payload._id({doc["_id"]}) 불일치");
                result.Add(doc);
            }
            return result;
        }

        public static BsonDocument FromJson(byte[] utf8, string table, string ctx)
        {
            if (!Schemas.TryGetValue(table, out var schema)) throw new ArgumentException($"JSON 테이블이 아님: {table}");
            string json;
            try { json = StrictUtf8.GetString(utf8); }
            catch (DecoderFallbackException ex) { throw new FormatException($"{ctx}: 올바른 UTF-8이 아님", ex); }

            JToken token;
            try
            {
                RejectLoneSurrogateEscapes(json, ctx);
                ValidateJsonTokens(json, ctx);
                using (var reader = new JsonTextReader(new StringReader(json))
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Double,
                    Culture = CultureInfo.InvariantCulture,
                })
                {
                    token = JToken.ReadFrom(reader, new JsonLoadSettings
                    {
                        CommentHandling = CommentHandling.Load,
                        LineInfoHandling = LineInfoHandling.Ignore,
                    });
                    if (reader.Read()) throw new FormatException($"{ctx}: JSON 뒤에 추가 내용");
                }
            }
            catch (JsonException ex) { throw new FormatException($"{ctx}: JSON 해석 실패 — {ex.Message}", ex); }

            if (!(token is JObject obj)) throw new FormatException($"{ctx}: JSON 루트가 객체가 아님 ({token?.Type})");
            return ReadObject(obj, schema, ctx);
        }

        /// <summary>
        /// \uD800 같은 짝 없는 surrogate 이스케이프 거부. Newtonsoft는 이를 U+FFFD로 바꿔 해석하므로 원문에서 먼저 검사한다.
        /// (json_valid를 통과한 텍스트에서 역슬래시는 문자열 안에만 나타난다.)
        /// </summary>
        static void RejectLoneSurrogateEscapes(string json, string ctx)
        {
            bool Hex(int at, out int value)
            {
                value = 0;
                if (at + 4 > json.Length) return false;
                return int.TryParse(json.Substring(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
            }
            for (int i = 0; i < json.Length - 1; i++)
            {
                if (json[i] != '\\') continue;
                if (json[++i] != 'u' || !Hex(i + 1, out int unit)) continue;
                i += 4;
                if (unit >= 0xD800 && unit <= 0xDBFF && i + 6 < json.Length && json[i + 1] == '\\' && json[i + 2] == 'u' &&
                    Hex(i + 3, out int low) && low >= 0xDC00 && low <= 0xDFFF)
                {
                    i += 6;
                    continue;
                }
                if (unit >= 0xD800 && unit <= 0xDFFF) throw new FormatException($"{ctx}: 짝 없는 surrogate 이스케이프 \\u{unit:X4}");
            }
        }

        static readonly char[] JsonLineBreaks = { '\r', '\n' };

        /// <summary>Newtonsoft가 중복 키나 0으로 반올림된 실수의 원문을 잃기 전에 확인한다.</summary>
        static void ValidateJsonTokens(string json, string ctx)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double })
            {
                var scopes = new Stack<HashSet<string>>();
                int line = 1, lineStart = 0;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.StartObject) scopes.Push(new HashSet<string>(StringComparer.Ordinal));
                    else if (reader.TokenType == JsonToken.EndObject) scopes.Pop();
                    else if (reader.TokenType == JsonToken.PropertyName && !scopes.Peek().Add((string)reader.Value))
                        throw new FormatException($"{ctx}: 같은 객체 안 중복 키 '{reader.Value}'");
                    else if (reader.TokenType == JsonToken.Float && reader.Value is double value && value == 0d)
                    {
                        while (line < reader.LineNumber)
                        {
                            int next = json.IndexOfAny(JsonLineBreaks, lineStart);
                            lineStart = next + 1;
                            if (json[next] == '\r' && lineStart < json.Length && json[lineStart] == '\n') lineStart++;
                            line++;
                        }

                        if (HasNonZeroSignificand(json, lineStart, lineStart + reader.LinePosition))
                            throw new FormatException($"{ctx}.{reader.Path}: JSON 실수 언더플로 (0이 아닌 값이 0으로 변환됨)");
                    }
                }
            }
        }

        static bool HasNonZeroSignificand(string json, int lineStart, int tokenEnd)
        {
            // LinePosition은 토큰 끝이다. 역순으로 읽으면서 지수부에서 본 숫자는 버린다.
            bool nonZero = false;
            for (int i = tokenEnd - 1; i >= lineStart; i--)
            {
                char c = json[i];
                if (c >= '1' && c <= '9') nonZero = true;
                else if (c == 'e' || c == 'E') nonZero = false;
                else if (c != '0' && c != '.' && c != '+' && c != '-') break;
            }
            return nonZero;
        }

        static BsonDocument ReadObject(JObject o, Field[] schema, string ctx)
        {
            foreach (var f in schema)
                if (o.Property(f.Name) == null) throw new FormatException($"{ctx}.{f.Name}: 필수 키 누락");
            var extra = o.Properties().Select(p => p.Name).Where(n => schema.All(f => f.Name != n)).ToList();
            if (extra.Count > 0 || o.Count != schema.Length) throw new FormatException($"{ctx}: 계약에 없는 키 [{string.Join(", ", extra)}]");
            var d = new BsonDocument();
            foreach (var f in schema) d[f.Name] = ReadValue(o.Property(f.Name).Value, f, $"{ctx}.{f.Name}");
            return d;
        }

        static BsonValue ReadValue(JToken t, Field f, string ctx)
        {
            JTokenType type = t?.Type ?? JTokenType.None;
            FormatException Wrong() => new FormatException($"{ctx}: {f.Kind} 계약과 다른 JSON 토큰 ({type})");
            switch (f.Kind)
            {
                case Kind.I32:
                case Kind.IdInt:
                {
                    long v = Integer(t, ctx, Wrong);
                    if (v < int.MinValue || v > int.MaxValue) throw new FormatException($"{ctx}: Int32 범위 초과 ({v})");
                    return new BsonValue((int)v);
                }
                case Kind.I64: return new BsonValue(Integer(t, ctx, Wrong));
                case Kind.F64:
                {
                    if (type != JTokenType.Float || !(((JValue)t).Value is double v)) throw Wrong();
                    if (!double.IsFinite(v)) throw new FormatException($"{ctx}: 유한한 실수가 아님 ({v})");
                    return new BsonValue(v);
                }
                case Kind.Bool:
                    if (type != JTokenType.Boolean) throw Wrong();
                    return new BsonValue((bool)((JValue)t).Value);
                case Kind.Str:
                case Kind.IdText:
                    if (type != JTokenType.String) throw Wrong();
                    return new BsonValue(CheckText((string)((JValue)t).Value, ctx));
                case Kind.StrOrNull:
                    if (type == JTokenType.Null) return BsonValue.Null;
                    if (type != JTokenType.String) throw Wrong();
                    return new BsonValue(CheckText((string)((JValue)t).Value, ctx));
                case Kind.Obj:
                    if (type != JTokenType.Object) throw Wrong();
                    return ReadObject((JObject)t, f.Child, ctx);
                case Kind.ObjOrNull:
                    if (type == JTokenType.Null) return BsonValue.Null;
                    if (type != JTokenType.Object) throw Wrong();
                    return ReadObject((JObject)t, f.Child, ctx);
                case Kind.Arr:
                {
                    if (type != JTokenType.Array) throw Wrong();
                    var arr = new BsonArray();
                    int i = 0;
                    foreach (var item in (JArray)t)
                    {
                        if (item.Type != JTokenType.Object) throw new FormatException($"{ctx}[{i}]: 객체가 아님 ({item.Type})");
                        arr.Add(ReadObject((JObject)item, f.Child, $"{ctx}[{i}]"));
                        i++;
                    }
                    return arr;
                }
                default: throw Wrong();
            }
        }

        /// <summary>JSON 정수 토큰만 받는다. 실수·문자열 토큰은 변환하지 않고, Int64를 넘는 값(BigInteger)은 거부한다.</summary>
        static long Integer(JToken t, string ctx, Func<FormatException> wrong)
        {
            if (t == null || t.Type != JTokenType.Integer) throw wrong();
            switch (((JValue)t).Value)
            {
                case long l: return l;
                case int i: return i;
                default: throw new FormatException($"{ctx}: Int64 범위 초과 ({t})");
            }
        }

        /// <summary>WorldState SQL 행을 DocumentMapper가 읽는 문서 타입으로 바꾼다 (Tick Int64, 나머지 Int32, RandomState Binary).</summary>
        public static BsonDocument WorldDocument(IReadOnlyList<object[]> rows)
        {
            string t = WorldTable.Name;
            if (rows.Count != 1) throw new FormatException($"{t}: {rows.Count}행 (1행이어야 함)");
            var r = rows[0];
            if (r.Length != WorldTable.Columns.Length) throw new FormatException($"{t}: 열 수 {r.Length}");
            long Int(int i) => r[i] is long v ? v : throw new FormatException($"{t}.{WorldTable.Columns[i]}: INTEGER가 아님 ({r[i]?.GetType().Name ?? "NULL"})");
            BsonValue Int32(int i)
            {
                long v = Int(i);
                if (v < int.MinValue || v > int.MaxValue) throw new FormatException($"{t}.{WorldTable.Columns[i]}: Int32 범위 초과 ({v})");
                return new BsonValue((int)v);
            }
            if (!(r[3] is byte[] random)) throw new FormatException($"{t}.random_state: BLOB이 아님");
            return new BsonDocument
            {
                ["_id"] = Int32(0),
                ["current_tick"] = new BsonValue(Int(1)),
                ["current_turn"] = Int32(2),
                ["random_state"] = new BsonValue(random),
                ["next_entity_id"] = Int32(4),
                ["next_inventory_instance_id"] = Int32(5),
                ["next_status_instance_id"] = Int32(6),
            };
        }
    }
}
