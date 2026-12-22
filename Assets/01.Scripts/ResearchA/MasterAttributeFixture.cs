using System;
using SQLiteMemoryEngine.ResearchData.Storage;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LiteDB;
using SQLite;

namespace SQLiteMemoryEngine.ResearchA
{
    public enum AType { Integer = 0, Real = 1, Text = 2, Boolean = 3, Null = 4 }

    public sealed class AEntry
    {
        public int Item, Attr; public AType Type; public object Value;   // Integer=long, Real=double, Text=string, Boolean=bool, Null=null
        public AEntry(int item, int attr, AType type, object value) { Item = item; Attr = attr; Type = type; Value = value; }
    }

    /// <summary>MasterAttributeFixtureV1: 발행 V2에 없는 Master 가변 속성 계약을 소형 격리 파일 6종으로 검증한다 (정식 V2 결과와 별개).</summary>
    public static class MasterAttributeFixture
    {
        public const string Name = "MasterAttributeFixtureV1";
        public static readonly int[] Items = { 1, 2, 3 };
        public static readonly MCol[] Cols = { new MCol("item_id", MType.Int32), new MCol("attribute_id", MType.Int32), new MCol("present", MType.Bool), new MCol("value_type", MType.Int32, true), new MCol("value", MType.Variant, true) };

        public static List<AEntry> Entries() => new List<AEntry>
        {
            new AEntry(1, 101, AType.Integer, 0L), new AEntry(1, 102, AType.Boolean, false), new AEntry(1, 103, AType.Real, 0.0), new AEntry(1, 104, AType.Text, "0"), new AEntry(1, 105, AType.Null, null),
            // (1,106)은 누락
            new AEntry(2, 101, AType.Integer, 9007199254740993L), new AEntry(2, 102, AType.Boolean, true), new AEntry(2, 103, AType.Real, 1.25), new AEntry(2, 104, AType.Text, ""),
            // (2,105)는 누락, (2,106)은 명시적 null
            new AEntry(2, 106, AType.Null, null),
        };

        /// <summary>조회 요청: 존재/누락/명시적 null/다른 Owner·Attribute/속성 없는 Item/없는 Item.</summary>
        public static List<(int item, int attr)> Requests()
        {
            var r = new List<(int, int)>();
            for (int a = 101; a <= 106; a++) r.Add((1, a));
            for (int a = 101; a <= 106; a++) r.Add((2, a));
            r.Add((3, 101)); r.Add((99, 101)); r.Add((1, 999));
            return r;
        }

        /// <summary>독립 기대 결과: 위 정의에서 직접 만든다 (어느 저장 경로의 결과도 쓰지 않는다).</summary>
        public static MResult Expected()
        {
            var map = Entries().ToDictionary(e => (e.Item, e.Attr));
            var res = new MResult(Cols);
            foreach (var (i, a) in Requests())
                res.Rows.Add(map.TryGetValue((i, a), out var e) ? new object[] { i, a, true, (int)e.Type, e.Value } : new object[] { i, a, false, null, null });
            return res;
        }

        /// <summary>수동 확정 기대값(독립 확인용): 0, false, 0.0, "0", null, 누락이 서로 다르다.</summary>
        public static List<string> SelfCheck()
        {
            var errors = new List<string>(); var e = Expected();
            void Eq(int row, params object[] want) { if (MStrict.Compare(new MResult(Cols) { Rows = { want } }, new MResult(Cols) { Rows = { e.Rows[row] } }) != null) errors.Add($"기대값 {row} 불일치"); }
            Eq(0, 1, 101, true, 0, 0L); Eq(1, 1, 102, true, 3, false); Eq(2, 1, 103, true, 1, 0.0); Eq(3, 1, 104, true, 2, "0"); Eq(4, 1, 105, true, 4, null); Eq(5, 1, 106, false, null, null);
            Eq(6, 2, 101, true, 0, 9007199254740993L); Eq(11, 2, 106, true, 4, null); Eq(10, 2, 105, false, null, null); Eq(12, 3, 101, false, null, null);
            if ((long)e.Rows[6][4] != 9007199254740993L) errors.Add("Int64 손실");
            if (MStrict.Compare(new MResult(Cols) { Rows = { new object[] { 1, 101, true, 0, 0L } } }, new MResult(Cols) { Rows = { new object[] { 1, 101, true, 0, 0.0 } } }) == null) errors.Add("Int64 0과 Real 0.0을 구분하지 못함");
            if (MStrict.Compare(new MResult(Cols) { Rows = { new object[] { 1, 101, true, 3, false } } }, new MResult(Cols) { Rows = { new object[] { 1, 101, true, 3, 0L } } }) == null) errors.Add("false와 0을 구분하지 못함");
            if (MStrict.Compare(new MResult(Cols) { Rows = { new object[] { 1, 101, true, 2, "0" } } }, new MResult(Cols) { Rows = { new object[] { 1, 101, true, 0, 0L } } }) == null) errors.Add("\"0\"과 0을 구분하지 못함");
            return errors;
        }

        /// <summary>거부해야 할 fixture 입력 검증. 정상이면 null.</summary>
        public static string Validate(IEnumerable<AEntry> entries, IEnumerable<int> items)
        {
            var seen = new HashSet<(int, int)>(); var itemSet = new HashSet<int>(items);
            foreach (var e in entries)
            {
                if (e.Item <= 0 || e.Attr <= 0) return $"({e.Item},{e.Attr}): 키는 양수여야 함";
                if (!itemSet.Contains(e.Item)) return $"({e.Item},{e.Attr}): 존재하지 않는 ItemId 참조";
                if (!seen.Add((e.Item, e.Attr))) return $"({e.Item},{e.Attr}): 중복 키";
                if (!Enum.IsDefined(typeof(AType), e.Type)) return $"({e.Item},{e.Attr}): 잘못된 Type {(int)e.Type}";
                bool slot = e.Type == AType.Integer ? e.Value is long : e.Type == AType.Real ? e.Value is double : e.Type == AType.Text ? e.Value is string : e.Type == AType.Boolean ? e.Value is bool : e.Value == null;
                if (!slot) return $"({e.Item},{e.Attr}): {e.Type}에 잘못된 값 슬롯 ({e.Value?.GetType().Name ?? "null"})";
                if (e.Value is double d && (double.IsNaN(d) || double.IsInfinity(d))) return $"({e.Item},{e.Attr}): 비유한 실수";
            }
            return null;
        }

        public static List<string> RejectionCheck()
        {
            var errors = new List<string>();
            void Need(string name, params AEntry[] bad) { if (Validate(bad, Items) == null) errors.Add(name + " 거부 실패"); }
            Need("중복 키", new AEntry(1, 1, AType.Null, null), new AEntry(1, 1, AType.Null, null));
            Need("잘못된 슬롯(Integer에 int)", new AEntry(1, 1, AType.Integer, 5));
            Need("잘못된 슬롯(Boolean에 long)", new AEntry(1, 1, AType.Boolean, 1L));
            Need("Null에 값", new AEntry(1, 1, AType.Null, 0L));
            Need("NaN", new AEntry(1, 1, AType.Real, double.NaN));
            Need("Infinity", new AEntry(1, 1, AType.Real, double.PositiveInfinity));
            Need("없는 ItemId", new AEntry(77, 1, AType.Null, null));
            Need("미정의 Type", new AEntry(1, 1, (AType)9, null));
            if (Validate(Entries(), Items) != null) errors.Add("정상 fixture가 거부됨");
            return errors;
        }

        // ---------------- 파일 작성 ----------------

        public static string FileName(string format, DataShape shape) => $"a10_{format}_{shape}" + (format == "SQLite" ? ".db" : ".litedb");

        public static void Build(string dir, string format, DataShape shape)
        {
            string err = Validate(Entries(), Items); if (err != null) throw new InvalidOperationException(err);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, FileName(format, shape));
            if (File.Exists(path)) File.Delete(path);
            if (format == "SQLite") BuildSqlite(path, shape); else BuildLite(path, shape);
        }

        static string Json(AEntry e)
        {
            string v = e.Type == AType.Integer ? ((long)e.Value).ToString(CultureInfo.InvariantCulture)
                : e.Type == AType.Real ? ((double)e.Value).ToString("R", CultureInfo.InvariantCulture).IndexOfAny(new[] { '.', 'E' }) < 0 ? ((double)e.Value).ToString("R", CultureInfo.InvariantCulture) + ".0" : ((double)e.Value).ToString("R", CultureInfo.InvariantCulture)
                : e.Type == AType.Text ? "\"" + ((string)e.Value).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
                : e.Type == AType.Boolean ? ((bool)e.Value ? "true" : "false") : "null";
            return $"\"{e.Attr}\":{{\"type\":{(int)e.Type},\"value\":{v}}}";
        }

        static void BuildSqlite(string path, DataShape shape)
        {
            using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
            {
                if (shape == DataShape.Document)
                {
                    db.Execute("CREATE TABLE a10_item_doc (document_id INTEGER NOT NULL PRIMARY KEY, payload TEXT NOT NULL CHECK (json_valid(payload) AND json_type(payload,'$.attrs') IS 'object')) STRICT");
                    foreach (int i in Items)
                        db.Execute("INSERT INTO a10_item_doc (document_id, payload) VALUES (?, ?)", i, $"{{\"_id\":{i},\"attrs\":{{{string.Join(",", Entries().Where(e => e.Item == i).Select(Json))}}}}}");
                }
                else
                {
                    db.Execute("PRAGMA foreign_keys=ON");
                    db.Execute("CREATE TABLE a10_item (item_id INTEGER NOT NULL PRIMARY KEY CHECK(item_id > 0)) STRICT");
                    db.Execute(@"CREATE TABLE a10_item_attribute (
                        item_id INTEGER NOT NULL REFERENCES a10_item (item_id), attribute_id INTEGER NOT NULL CHECK(attribute_id > 0),
                        value_type INTEGER NOT NULL, int64_value INTEGER, real_value REAL, text_value TEXT, bool_value INTEGER,
                        PRIMARY KEY (item_id, attribute_id),
                        CHECK ((value_type = 0 AND int64_value IS NOT NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL)
                            OR (value_type = 1 AND int64_value IS NULL AND real_value IS NOT NULL AND text_value IS NULL AND bool_value IS NULL)
                            OR (value_type = 2 AND int64_value IS NULL AND real_value IS NULL AND text_value IS NOT NULL AND bool_value IS NULL)
                            OR (value_type = 3 AND int64_value IS NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NOT NULL AND bool_value IN (0, 1))
                            OR (value_type = 4 AND int64_value IS NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL))) STRICT");
                    foreach (int i in Items) db.Execute("INSERT INTO a10_item (item_id) VALUES (?)", i);
                    foreach (var e in Entries())
                        db.Execute("INSERT INTO a10_item_attribute (item_id, attribute_id, value_type, int64_value, real_value, text_value, bool_value) VALUES (?,?,?,?,?,?,?)",
                            e.Item, e.Attr, (int)e.Type, e.Type == AType.Integer ? e.Value : null, e.Type == AType.Real ? e.Value : null, e.Type == AType.Text ? e.Value : null, e.Type == AType.Boolean ? (object)((bool)e.Value ? 1 : 0) : null);
                }
            }
        }

        static BsonValue Bson(AEntry e) => e.Type == AType.Integer ? new BsonValue((long)e.Value) : e.Type == AType.Real ? new BsonValue((double)e.Value) : e.Type == AType.Text ? new BsonValue((string)e.Value)
            : e.Type == AType.Boolean ? new BsonValue((bool)e.Value) : BsonValue.Null;

        static void BuildLite(string path, DataShape shape)
        {
            using (var db = new LiteDatabase($"Filename={path};"))
            {
                if (shape == DataShape.Relational)
                {
                    var owners = db.GetCollection("a10_item");
                    foreach (int i in Items) owners.Insert(new BsonDocument { ["_id"] = i });
                    var c = db.GetCollection("a10_item_attribute");
                    foreach (var e in Entries())
                        c.Insert(new BsonDocument { ["_id"] = DocumentMapper.CompositeId(e.Item, e.Attr), ["item_id"] = e.Item, ["attribute_id"] = e.Attr, ["value_type"] = (int)e.Type, ["value"] = Bson(e) });
                }
                else
                {
                    var c = db.GetCollection("a10_item");
                    foreach (int i in Items)
                    {
                        var attrs = new BsonDocument();
                        foreach (var e in Entries().Where(x => x.Item == i))
                            attrs[e.Attr.ToString(CultureInfo.InvariantCulture)] = shape == DataShape.Document ? new BsonDocument { ["type"] = (int)e.Type, ["value"] = Bson(e) } : Bson(e);
                        c.Insert(new BsonDocument { ["_id"] = i, [shape == DataShape.Document ? "attrs" : "attributes"] = attrs });
                    }
                }
            }
        }

        // ---------------- 읽기 경로 ----------------

        public sealed class AWide
        {
            public long? ValueType { get; set; } public long? I64 { get; set; } public double? Real { get; set; } public string Text { get; set; } public long? Bool { get; set; } public long? Present { get; set; } public string Jt { get; set; }
        }

        static string SqliteSql(DataShape shape, int attr)
        {
            if (shape != DataShape.Document)
                return "SELECT value_type AS ValueType, int64_value AS I64, real_value AS Real, text_value AS Text, bool_value AS Bool, 1 AS Present, NULL AS Jt FROM a10_item_attribute WHERE item_id = ? AND attribute_id = ?";
            string p = $"'$.attrs.\"{attr.ToString(CultureInfo.InvariantCulture)}\"'", v = $"'$.attrs.\"{attr.ToString(CultureInfo.InvariantCulture)}\".value'";
            string tag = $"'$.attrs.\"{attr.ToString(CultureInfo.InvariantCulture)}\".type'";
            return $"SELECT CASE WHEN json_type(payload, {tag}) = 'integer' THEN json_extract(payload, {tag}) END AS ValueType, CASE WHEN json_type(payload, {v}) = 'integer' THEN json_extract(payload, {v}) END AS I64, " +
                   $"CASE WHEN json_type(payload, {v}) = 'real' THEN json_extract(payload, {v}) END AS Real, CASE WHEN json_type(payload, {v}) = 'text' THEN json_extract(payload, {v}) END AS Text, " +
                   $"CASE json_type(payload, {v}) WHEN 'true' THEN 1 WHEN 'false' THEN 0 END AS Bool, CASE WHEN json_type(payload, {p}) IS NOT NULL THEN 1 END AS Present, json_type(payload, {v}) AS Jt " +
                   "FROM a10_item_doc WHERE document_id = ? AND ? IS NOT NULL";
        }

        static object[] FromWide(int item, int attr, AWide w, bool doc)
        {
            if (w == null || w.Present == null) return new object[] { item, attr, false, null, null };
            if (w.ValueType == null || w.ValueType < 0 || w.ValueType > 4) throw new InvalidOperationException($"({item},{attr}): 잘못된 value_type {w.ValueType}");
            var t = (AType)(int)w.ValueType.Value; object value;
            int slots = (w.I64 != null ? 1 : 0) + (w.Real != null ? 1 : 0) + (w.Text != null ? 1 : 0) + (w.Bool != null ? 1 : 0);
            if (slots != (t == AType.Null ? 0 : 1)) throw new InvalidOperationException($"({item},{attr}): {t}의 값 슬롯 {slots}개");
            if (doc) { string want = t == AType.Integer ? "integer" : t == AType.Real ? "real" : t == AType.Text ? "text" : t == AType.Boolean ? (w.Bool == 1 ? "true" : "false") : "null"; if (w.Jt != want) throw new InvalidOperationException($"({item},{attr}): JSON 토큰 {w.Jt} ≠ 태그 {t}"); }
            switch (t)
            {
                case AType.Integer: value = w.I64 ?? throw new InvalidOperationException($"({item},{attr}): Integer 슬롯 없음"); break;
                case AType.Real:
                    if (!w.Real.HasValue || double.IsNaN(w.Real.Value) || double.IsInfinity(w.Real.Value)) throw new InvalidOperationException($"({item},{attr}): 유한 Real 슬롯 필요");
                    value = w.Real.Value; break;
                case AType.Text: value = w.Text ?? throw new InvalidOperationException($"({item},{attr}): Text 슬롯 없음"); break;
                case AType.Boolean:
                    if (w.Bool != 0 && w.Bool != 1) throw new InvalidOperationException($"({item},{attr}): Boolean 슬롯은 0 또는 1이어야 함");
                    value = w.Bool == 1; break;
                default: if (w.I64 != null || w.Real != null || w.Text != null || w.Bool != null) throw new InvalidOperationException($"({item},{attr}): Null에 값 슬롯"); value = null; break;
            }
            return new object[] { item, attr, true, (int)t, value };
        }

        public static MResult ReadSqliteOrm(string path, DataShape shape)
        {
            var res = new MResult(Cols);
            using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly))
                foreach (var (i, a) in Requests())
                {
                    var rows = db.Query<AWide>(SqliteSql(shape, a), i, a);
                    if (rows.Count > 1) throw new InvalidOperationException($"({i},{a}): 중복 키");
                    res.Rows.Add(FromWide(i, a, rows.FirstOrDefault(), shape == DataShape.Document));
                }
            return res;
        }

        public static MResult ReadSqliteNative(string path, DataShape shape)
        {
            var res = new MResult(Cols);
            using (var conn = new SqliteNativeConnection(path, true))
            {
                if (!conn.IsOpen) throw new InvalidOperationException("열기 실패: " + conn.LastError);
                foreach (var (i, a) in Requests())
                {
                    AWide w = null;
                    bool ok = conn.ExecuteQuery(SqliteSql(shape, a), new object[] { i, a }, s =>
                    {
                        if (w != null) throw new InvalidOperationException($"({i},{a}): 중복 키");
                        long? L(int k) => SqliteNativeConnection.GetColumnType(s, k) == 5 ? (long?)null : SqliteNativeConnection.GetLong(s, k);
                        w = new AWide
                        {
                            ValueType = L(0), I64 = L(1), Real = SqliteNativeConnection.GetColumnType(s, 2) == 2 ? SqliteNativeConnection.GetDouble(s, 2) : (double?)null,
                            Text = SqliteNativeConnection.GetColumnType(s, 3) == 3 ? SqliteNativeConnection.GetString(s, 3) : null, Bool = L(4), Present = L(5),
                            Jt = SqliteNativeConnection.GetColumnType(s, 6) == 3 ? SqliteNativeConnection.GetString(s, 6) : null,
                        };
                    });
                    if (!ok) throw new InvalidOperationException("실행 실패: " + conn.LastError);
                    res.Rows.Add(FromWide(i, a, w, shape == DataShape.Document));
                }
            }
            return res;
        }

        static AType TypeOf(BsonValue v)
        {
            if (v.IsInt64) return AType.Integer; if (v.IsDouble) return AType.Real; if (v.IsString) return AType.Text; if (v.IsBoolean) return AType.Boolean; if (v.IsNull) return AType.Null;
            throw new InvalidOperationException("지원하지 않는 BSON 타입 " + v.Type);
        }

        static object Plain(BsonValue v, AType t) => t == AType.Integer ? (object)v.AsInt64 : t == AType.Real ? v.AsDouble : t == AType.Text ? v.AsString : t == AType.Boolean ? (object)v.AsBoolean : null;

        public static MResult ReadLite(string path, DataShape shape)
        {
            var res = new MResult(Cols);
            using (var db = new LiteDatabase($"Filename={path};ReadOnly=true;"))
                foreach (var (i, a) in Requests())
                {
                    BsonValue v = null; BsonValue tag = null; bool present;
                    if (shape == DataShape.Relational)
                    {
                        var d = db.GetCollection("a10_item_attribute").FindById(DocumentMapper.CompositeId(i, a));
                        present = d != null;
                        if (present)
                        {
                            if (!d["item_id"].IsInt32 || d["item_id"].AsInt32 != i || !d["attribute_id"].IsInt32 || d["attribute_id"].AsInt32 != a || db.GetCollection("a10_item").FindById(i) == null)
                                throw new InvalidOperationException($"({i},{a}): 키 또는 소유자 참조 불일치");
                            if (!d.ContainsKey("value") || !d.ContainsKey("value_type")) throw new InvalidOperationException($"({i},{a}): 필수 값 또는 타입 필드 누락");
                            v = d["value"]; tag = d["value_type"];
                        }
                    }
                    else
                    {
                        var d = db.GetCollection("a10_item").FindById(i);
                        string field = shape == DataShape.Document ? "attrs" : "attributes";
                        if (d != null && (!d.ContainsKey(field) || !d[field].IsDocument)) throw new InvalidOperationException($"({i},{a}): 속성 문서 누락 또는 타입 불일치");
                        var attrs = d == null ? null : d[field].AsDocument;
                        string key = a.ToString(CultureInfo.InvariantCulture);
                        present = attrs != null && attrs.ContainsKey(key);
                        if (present)
                        {
                            if (shape == DataShape.Document)
                            {
                                if (!attrs[key].IsDocument) throw new InvalidOperationException($"({i},{a}): 속성 값 문서 필요");
                                var e = attrs[key].AsDocument;
                                if (!e.ContainsKey("type") || !e.ContainsKey("value")) throw new InvalidOperationException($"({i},{a}): 타입 또는 값 필드 누락");
                                tag = e["type"]; v = e["value"];
                            }
                            else v = attrs[key];
                        }
                    }
                    if (!present) { res.Rows.Add(new object[] { i, a, false, null, null }); continue; }
                    var t = TypeOf(v);
                    if (t == AType.Real && (double.IsNaN(v.AsDouble) || double.IsInfinity(v.AsDouble))) throw new InvalidOperationException($"({i},{a}): 비유한 Real");
                    if (tag != null && (!tag.IsInt32 || tag.AsInt32 != (int)t)) throw new InvalidOperationException($"({i},{a}): value_type {tag} ≠ BSON {v.Type}");
                    res.Rows.Add(new object[] { i, a, true, (int)t, Plain(v, t) });
                }
            return res;
        }

        public static MResult Read(string engine, string path, DataShape shape) =>
            engine == "SQLiteNative" ? ReadSqliteNative(path, shape) : engine == "SQLiteORM" ? ReadSqliteOrm(path, shape) : ReadLite(path, shape);

        /// <summary>파일 손상·변조 경계: 값 슬롯이 둘이거나 타입 태그와 값이 어긋난 행은 읽기에서 거부돼야 한다. 거부되지 않은 변조 이름을 돌려준다.</summary>
        public static List<string> CorruptionCheck(string dir)
        {
            Directory.CreateDirectory(dir);
            var survivors = new List<string>();
            string path = Path.Combine(dir, "a10_corrupt.db");
            void Need(string name, Action<SQLiteConnection> mutate, DataShape shape)
            {
                if (File.Exists(path)) File.Delete(path);
                if (shape == DataShape.Document)
                {
                    using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
                    { db.Execute("CREATE TABLE a10_item_doc (document_id INTEGER NOT NULL PRIMARY KEY, payload TEXT NOT NULL) STRICT"); mutate(db); }
                }
                else
                {
                    using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
                    { db.Execute("CREATE TABLE a10_item_attribute (item_id INTEGER NOT NULL, attribute_id INTEGER NOT NULL, value_type INTEGER NOT NULL, int64_value INTEGER, real_value REAL, text_value TEXT, bool_value INTEGER, PRIMARY KEY (item_id, attribute_id)) STRICT"); mutate(db); }
                }
                bool rejected = false;
                try { ReadSqliteNative(path, shape); } catch (InvalidOperationException) { rejected = true; }
                if (!rejected) survivors.Add(name + " (Native)");
                rejected = false;
                try { ReadSqliteOrm(path, shape); } catch (InvalidOperationException) { rejected = true; }
                if (!rejected) survivors.Add(name + " (ORM)");
            }
            Need("EAV Integer 태그에 Text 슬롯", db => db.Execute("INSERT INTO a10_item_attribute VALUES (1,101,0,NULL,NULL,'x',NULL)"), DataShape.Relational);
            Need("EAV 값 슬롯 2개", db => db.Execute("INSERT INTO a10_item_attribute VALUES (1,101,0,5,1.5,NULL,NULL)"), DataShape.Relational);
            Need("EAV 범위 밖 value_type", db => db.Execute("INSERT INTO a10_item_attribute VALUES (1,101,9,NULL,NULL,NULL,NULL)"), DataShape.Relational);
            Need("EAV Boolean 2", db => db.Execute("INSERT INTO a10_item_attribute VALUES (1,102,3,NULL,NULL,NULL,2)"), DataShape.Relational);
            Need("EAV Boolean NULL", db => db.Execute("INSERT INTO a10_item_attribute VALUES (1,102,3,NULL,NULL,NULL,NULL)"), DataShape.Sparse);
            Need("JSON 태그 Integer, 값 Text", db => db.Execute("INSERT INTO a10_item_doc VALUES (1, '{\"_id\":1,\"attrs\":{\"101\":{\"type\":0,\"value\":\"7\"}}}')"), DataShape.Document);
            Need("JSON 태그 Boolean, 값 숫자 1", db => db.Execute("INSERT INTO a10_item_doc VALUES (1, '{\"_id\":1,\"attrs\":{\"101\":{\"type\":3,\"value\":1}}}')"), DataShape.Document);
            Need("JSON 문자열 타입 태그", db => db.Execute("INSERT INTO a10_item_doc VALUES (1, '{\"_id\":1,\"attrs\":{\"101\":{\"type\":\"0\",\"value\":7}}}')"), DataShape.Document);
            Need("JSON 명시적 Null의 value 누락", db => db.Execute("INSERT INTO a10_item_doc VALUES (1, '{\"_id\":1,\"attrs\":{\"105\":{\"type\":4}}}')"), DataShape.Document);
            Need("JSON 비유한 Real", db => db.Execute("INSERT INTO a10_item_doc VALUES (1, '{\"_id\":1,\"attrs\":{\"103\":{\"type\":1,\"value\":1e999}}}')"), DataShape.Document);
            if (File.Exists(path)) File.Delete(path);

            BuildSqlite(path, DataShape.Relational);
            using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite))
            {
                try { db.Execute("INSERT INTO a10_item_attribute VALUES (1,999,3,NULL,NULL,NULL,NULL)"); survivors.Add("EAV CHECK Boolean NULL 삽입 허용"); }
                catch (SQLiteException) { }
            }
            File.Delete(path);

            string litePath = Path.Combine(dir, "a10_corrupt.litedb");
            void NeedLite(string name, DataShape shape, Action<LiteDatabase> mutate)
            {
                if (File.Exists(litePath)) File.Delete(litePath);
                BuildLite(litePath, shape);
                using (var db = new LiteDatabase(litePath)) mutate(db);
                try { ReadLite(litePath, shape); survivors.Add(name); }
                catch (InvalidOperationException) { }
            }
            void Relational(LiteDatabase db, Action<BsonDocument> mutate)
            {
                var c = db.GetCollection("a10_item_attribute");
                var d = c.FindById(DocumentMapper.CompositeId(1, 105)); mutate(d); c.Update(d);
            }
            void Document(LiteDatabase db, Action<BsonDocument> mutate)
            {
                var c = db.GetCollection("a10_item"); var d = c.FindById(1);
                mutate(d["attrs"].AsDocument["105"].AsDocument); c.Update(d);
            }
            NeedLite("BSON Relational 명시적 Null의 value 누락", DataShape.Relational, db => Relational(db, d => d.Remove("value")));
            NeedLite("BSON Relational 필수 타입 누락", DataShape.Relational, db => Relational(db, d => d.Remove("value_type")));
            NeedLite("BSON Relational 논리 키 불일치", DataShape.Relational, db => Relational(db, d => d["item_id"] = 2));
            NeedLite("BSON Relational 소유자 없음", DataShape.Relational, db => db.GetCollection("a10_item").Delete(1));
            NeedLite("BSON Document 명시적 Null의 value 누락", DataShape.Document, db => Document(db, d => d.Remove("value")));
            NeedLite("BSON Document 필수 타입 누락", DataShape.Document, db => Document(db, d => d.Remove("type")));
            NeedLite("BSON Sparse 속성 문서 누락", DataShape.Sparse, db => { var c = db.GetCollection("a10_item"); var d = c.FindById(1); d.Remove("attributes"); c.Update(d); });
            if (File.Exists(litePath)) File.Delete(litePath);
            return survivors;
        }
    }
}
