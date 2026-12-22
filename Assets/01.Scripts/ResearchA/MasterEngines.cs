using System;
using SQLiteMemoryEngine.ResearchData.Storage;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LiteDB;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchA
{
    /// <summary>한 엔진 × Shape 조합의 실제 조회 경로. 실행마다 같은 MResult 계약을 돌려준다.</summary>
    public interface IMasterBackend : IDisposable
    {
        string Name { get; }
        double ConnectMs { get; }
        /// <summary>SQL 컴파일/Statement 준비. 여러 번 호출해도 안전하다.</summary>
        void Prepare(MQuery q);
        MResult Run(MQuery q);
        string Plan(MQuery q);
        List<string> IndexProfile();
    }

    /// <summary>SQL 생성기. 식별자는 MTables 스키마에서만 오고 값은 항상 바인딩 파라미터다. Document는 json_extract로 payload에서 읽는다.</summary>
    public static class MSql
    {
        public static string Col(bool doc, string alias, MTable t, string col)
        {
            if (!doc) return alias + "." + col;
            if (!t.Composite && t.Cols[t.Key[0]].Name == col) return alias + ".document_id";
            return $"json_extract({alias}.payload,'$.{col}')";
        }

        static string From(bool doc, MTable t, string alias) => t.Name + " " + alias;

        /// <summary>출력 컬럼 위치 k의 별칭: Int32/Int64는 I{k}, Text는 S{k}.</summary>
        public static string Alias(MCol c, int k) => (c.Type == MType.Text ? "S" : "I") + k;

        public static (string sql, object[] args) Build(bool doc, MQuery q)
        {
            var item = MTables.Get("v2_item_definition");
            string C(string a, MTable t, string col) => Col(doc, a, t, col);
            string Sel(params string[] exprs) => string.Join(", ", exprs.Select((e, k) => e + " AS " + Alias(q.OutputCols[k], k)));
            switch (q.Kind)
            {
                case MKind.Pk:
                {
                    var t = q.Table;
                    string sel = Sel(t.Cols.Select(c => C("t", t, c.Name)).ToArray());
                    if (!t.Composite) return ($"SELECT {sel} FROM {From(doc, t, "t")} WHERE {C("t", t, t.Cols[t.Key[0]].Name)} = ?", new object[] { q.K1 });
                    if (doc) return ($"SELECT {sel} FROM {From(doc, t, "t")} WHERE t.document_id = ?", new object[] { DocumentMapper.CompositeId(q.K1, q.K2) });
                    return ($"SELECT {sel} FROM {From(doc, t, "t")} WHERE t.{t.Cols[t.Key[0]].Name} = ? AND t.{t.Cols[t.Key[1]].Name} = ?", new object[] { q.K1, q.K2 });
                }
                case MKind.ItemRange:
                    return ($"SELECT {Sel(C("i", item, "item_id"), C("i", item, "name"), C("i", item, "price"), C("i", item, "rarity"))} FROM {From(doc, item, "i")} " +
                            $"WHERE {C("i", item, "item_id")} >= ? AND {C("i", item, "item_id")} <= ? ORDER BY {C("i", item, "item_id")}", new object[] { q.K1, q.K2 });
                case MKind.ItemFilter:
                {
                    string order = q.Order == MOrder.IdAsc ? C("i", item, "item_id") : q.Order == MOrder.PriceAscIdAsc ? C("i", item, "price") + ", " + C("i", item, "item_id") : C("i", item, "price") + " DESC, " + C("i", item, "item_id");
                    return ($"SELECT {Sel(C("i", item, "item_id"), C("i", item, "name"), C("i", item, "item_type"), C("i", item, "rarity"), C("i", item, "required_level"), C("i", item, "price"))} FROM {From(doc, item, "i")} " +
                            $"WHERE {Filter(doc, item)} ORDER BY {order}", new object[] { q.ItemType, q.MinRarity, q.MaxLevel });
                }
                case MKind.ItemEffects:
                {
                    var link = MTables.Get("v2_item_effect_link"); var eff = MTables.Get("v2_effect_definition");
                    return ($"SELECT {Sel(C("i", item, "item_id"), C("i", item, "name"), C("e", eff, "effect_id"), C("e", eff, "effect_type"), C("e", eff, "value"))} " +
                            $"FROM {From(doc, item, "i")} JOIN {From(doc, link, "l")} ON {C("l", link, "item_id")} = {C("i", item, "item_id")} JOIN {From(doc, eff, "e")} ON {C("e", eff, "effect_id")} = {C("l", link, "effect_id")} " +
                            $"WHERE {C("i", item, "item_id")} = ? ORDER BY {C("e", eff, "effect_id")}", new object[] { q.K1 });
                }
                case MKind.QuestChain:
                {
                    var quest = MTables.Get("v2_quest_definition"); var rew = MTables.Get("v2_quest_reward"); var link = MTables.Get("v2_item_effect_link"); var eff = MTables.Get("v2_effect_definition");
                    return ($"SELECT {Sel(C("q", quest, "quest_id"), C("q", quest, "name"), C("i", item, "item_id"), C("i", item, "name"), C("r", rew, "quantity"), C("e", eff, "effect_id"), C("e", eff, "effect_type"), C("e", eff, "value"))} " +
                            $"FROM {From(doc, quest, "q")} JOIN {From(doc, rew, "r")} ON {C("r", rew, "quest_id")} = {C("q", quest, "quest_id")} JOIN {From(doc, item, "i")} ON {C("i", item, "item_id")} = {C("r", rew, "item_id")} " +
                            $"LEFT JOIN {From(doc, link, "l")} ON {C("l", link, "item_id")} = {C("i", item, "item_id")} LEFT JOIN {From(doc, eff, "e")} ON {C("e", eff, "effect_id")} = {C("l", link, "effect_id")} " +
                            $"WHERE {C("q", quest, "quest_id")} = ? ORDER BY {C("i", item, "item_id")}, {C("e", eff, "effect_id")}", new object[] { q.K1 });
                }
                case MKind.PriceScalar:
                    return ($"SELECT {Sel(C("i", item, "price"))} FROM {From(doc, item, "i")} WHERE {C("i", item, "item_id")} = ?", new object[] { q.K1 });
                case MKind.Aggregate:
                    return ($"SELECT COUNT(*) AS I0, SUM({C("i", item, "price")}) AS I1 FROM {From(doc, item, "i")} WHERE {Filter(doc, item)}", new object[] { q.ItemType, q.MinRarity, q.MaxLevel });
            }
            throw new InvalidOperationException("알 수 없는 쿼리 종류 " + q.Kind);
        }

        static string Filter(bool doc, MTable item) =>
            $"{Col(doc, "i", item, "item_type")} = ? AND {Col(doc, "i", item, "rarity")} >= ? AND {Col(doc, "i", item, "required_level")} <= ?";

        /// <summary>전체 적재용: 테이블의 모든 컬럼을 위치 별칭으로 읽는다.</summary>
        public static string LoadSql(bool doc, MTable t) =>
            "SELECT " + string.Join(", ", t.Cols.Select((c, k) => Col(doc, "t", t, c.Name) + " AS " + Alias(c, k))) + " FROM " + t.Name + " t";

        /// <summary>셀 변환: SQLite INTEGER(Int64) → 논리 Int32는 범위 확인 후만 허용.</summary>
        public static object Cell(long v, MType type, string what)
        {
            if (type == MType.Int64) return v;
            if (v < int.MinValue || v > int.MaxValue) throw new OverflowException($"{what}: {v}는 Int32 범위 밖");
            return (int)v;
        }
    }

    /// <summary>sqlite-net 결과 DTO: nullable/기본값 없는 위치 컬럼. SQL이 선택하지 않은 슬롯은 null로 남고 결과에 쓰이지 않는다.</summary>
    public sealed class MWide
    {
        public long? I0 { get; set; } public long? I1 { get; set; } public long? I2 { get; set; } public long? I3 { get; set; }
        public long? I4 { get; set; } public long? I5 { get; set; } public long? I6 { get; set; } public long? I7 { get; set; }
        public string S0 { get; set; } public string S1 { get; set; } public string S2 { get; set; } public string S3 { get; set; }
        public string S4 { get; set; } public string S5 { get; set; } public string S6 { get; set; } public string S7 { get; set; }

        public long? I(int k) { switch (k) { case 0: return I0; case 1: return I1; case 2: return I2; case 3: return I3; case 4: return I4; case 5: return I5; case 6: return I6; case 7: return I7; } throw new IndexOutOfRangeException(); }
        public string S(int k) { switch (k) { case 0: return S0; case 1: return S1; case 2: return S2; case 3: return S3; case 4: return S4; case 5: return S5; case 6: return S6; case 7: return S7; } throw new IndexOutOfRangeException(); }
    }

    sealed class SqliteNativeBackend : IMasterBackend
    {
        readonly SqliteNativeConnection conn; readonly bool doc; readonly string name;
        readonly Dictionary<MQuery, (string sql, object[] args, IntPtr stmt)> prepared = new Dictionary<MQuery, (string, object[], IntPtr)>();
        public string Name => name; public double ConnectMs { get; }

        public SqliteNativeBackend(string path, DataShape shape)
        {
            var sw = Stopwatch.StartNew();
            conn = new SqliteNativeConnection(path, true);
            if (!conn.IsOpen) throw new InvalidOperationException("SQLite 열기 실패: " + conn.LastError);
            doc = shape == DataShape.Document; name = "SQLiteNative/" + shape;
            ConnectMs = sw.Elapsed.TotalMilliseconds;
        }

        public void Prepare(MQuery q)
        {
            if (prepared.ContainsKey(q)) return;
            var (sql, args) = MSql.Build(doc, q);
            IntPtr stmt = conn.PrepareStatement(sql);
            if (stmt == IntPtr.Zero) throw new InvalidOperationException("prepare 실패: " + conn.LastError + " — " + sql);
            prepared[q] = (sql, args, stmt);
        }

        public MResult Run(MQuery q)
        {
            Prepare(q);
            var (sql, args, stmt) = prepared[q];
            var cols = q.OutputCols; var res = new MResult(cols);
            Exception error = null;
            bool ok = conn.ExecutePrepared(stmt, args, s =>
            {
                if (error != null) return;
                try
                {
                    var row = new object[cols.Length];
                    for (int k = 0; k < cols.Length; k++)
                    {
                        int type = SqliteNativeConnection.GetColumnType(s, k);   // 1 INTEGER, 3 TEXT, 5 NULL
                        if (type == 5) { if (!cols[k].Nullable) throw new InvalidOperationException($"{cols[k].Name}: NOT NULL 컬럼에서 NULL"); row[k] = null; continue; }
                        if (cols[k].Type == MType.Text) { if (type != 3) throw new InvalidOperationException($"{cols[k].Name}: TEXT 아님 (type {type})"); row[k] = SqliteNativeConnection.GetString(s, k); }
                        else { if (type != 1) throw new InvalidOperationException($"{cols[k].Name}: INTEGER 아님 (type {type})"); row[k] = MSql.Cell(SqliteNativeConnection.GetLong(s, k), cols[k].Type, cols[k].Name); }
                    }
                    res.Rows.Add(row);
                }
                catch (Exception ex) { error = ex; }
            });
            if (error != null) throw error;
            if (!ok) throw new InvalidOperationException("실행 실패: " + conn.LastError + " — " + sql);
            return res;
        }

        public string Plan(MQuery q) { Prepare(q); return prepared[q].sql; }

        public List<string> IndexProfile()
        {
            var list = new List<string>();
            conn.ExecuteQuery("SELECT name, tbl_name FROM sqlite_master WHERE type='index' AND tbl_name IN (" + string.Join(",", MTables.All.Select(t => "'" + t.Name + "'")) + ") ORDER BY 1",
                s => list.Add(SqliteNativeConnection.GetString(s, 0) + " ON " + SqliteNativeConnection.GetString(s, 1)));
            return list;
        }

        public void Dispose() { foreach (var p in prepared.Values) SqliteNativeConnection.FinalizeStatement(p.stmt); prepared.Clear(); conn.Dispose(); }
    }

    sealed class SqliteOrmBackend : IMasterBackend
    {
        readonly SQLiteConnection db; readonly bool doc; readonly string name;
        readonly Dictionary<MQuery, (string sql, object[] args)> prepared = new Dictionary<MQuery, (string, object[])>();
        public string Name => name; public double ConnectMs { get; }

        public SqliteOrmBackend(string path, DataShape shape)
        {
            var sw = Stopwatch.StartNew();
            db = new SQLiteConnection(path, SQLiteOpenFlags.ReadOnly);
            doc = shape == DataShape.Document; name = "SQLiteORM/" + shape;
            ConnectMs = sw.Elapsed.TotalMilliseconds;
        }

        public void Prepare(MQuery q) { if (!prepared.ContainsKey(q)) prepared[q] = MSql.Build(doc, q); }

        public MResult Run(MQuery q)
        {
            Prepare(q);
            var (sql, args) = prepared[q];
            var cols = q.OutputCols; var res = new MResult(cols);
            foreach (var w in db.Query<MWide>(sql, args))
            {
                var row = new object[cols.Length];
                for (int k = 0; k < cols.Length; k++)
                {
                    if (cols[k].Type == MType.Text) { string s = w.S(k); if (s == null && !cols[k].Nullable) throw new InvalidOperationException($"{cols[k].Name}: NOT NULL 컬럼에서 NULL"); row[k] = s; }
                    else
                    {
                        long? v = w.I(k);
                        if (v == null) { if (!cols[k].Nullable) throw new InvalidOperationException($"{cols[k].Name}: NOT NULL 컬럼에서 NULL"); row[k] = null; }
                        else row[k] = MSql.Cell(v.Value, cols[k].Type, cols[k].Name);
                    }
                }
                res.Rows.Add(row);
            }
            return res;
        }

        public string Plan(MQuery q) { Prepare(q); return prepared[q].sql; }

        public List<string> IndexProfile() =>
            db.Query<MWide>("SELECT name AS S0, tbl_name AS S1 FROM sqlite_master WHERE type='index' AND tbl_name IN (" + string.Join(",", MTables.All.Select(t => "'" + t.Name + "'")) + ") ORDER BY 1")
              .Select(w => w.S0 + " ON " + w.S1).ToList();

        public void Dispose() => db.Dispose();
    }

    sealed class LiteDbBackend : IMasterBackend
    {
        readonly LiteDatabase db; readonly string name;
        readonly Dictionary<string, ILiteCollection<BsonDocument>> cols = new Dictionary<string, ILiteCollection<BsonDocument>>();
        public string Name => name; public double ConnectMs { get; }

        public LiteDbBackend(string path, DataShape shape)
        {
            var sw = Stopwatch.StartNew();
            db = new LiteDatabase($"Filename={path};ReadOnly=true;");
            name = "LiteDB/" + shape;
            foreach (var t in MTables.All) cols[t.Name] = db.GetCollection(t.Name);
            ConnectMs = sw.Elapsed.TotalMilliseconds;
        }

        public void Prepare(MQuery q) { }

        ILiteCollection<BsonDocument> Coll(string n) => cols[n];

        // 실제 BsonValue 타입을 확인한다: 단일 키는 _id, 그 외 필드는 이름 그대로. Int32/String이 아니면 오류.
        public static object Get(BsonDocument d, MTable t, MCol c)
        {
            bool isKey = !t.Composite && t.Cols[t.Key[0]].Name == c.Name;
            BsonValue v = isKey ? d["_id"] : d[c.Name];
            if (v.IsNull || v.IsMinValue) throw new InvalidOperationException($"{t.Name}.{c.Name}: 값 없음");
            if (c.Type == MType.Text) return v.IsString ? v.AsString : throw new InvalidOperationException($"{t.Name}.{c.Name}: BSON String 아님 ({v.Type})");
            if (c.Type == MType.Int64) return v.IsInt64 ? v.AsInt64 : throw new InvalidOperationException($"{t.Name}.{c.Name}: BSON Int64 아님 ({v.Type})");
            return v.IsInt32 ? v.AsInt32 : throw new InvalidOperationException($"{t.Name}.{c.Name}: BSON Int32 아님 ({v.Type})");
        }

        static object[] Row(BsonDocument d, MTable t, params string[] names) => names.Select(n => Get(d, t, t.Cols[t.ColIndex(n)])).ToArray();

        public MResult Run(MQuery q)
        {
            var res = new MResult(q.OutputCols);
            var item = MTables.Get("v2_item_definition");
            switch (q.Kind)
            {
                case MKind.Pk:
                {
                    var t = q.Table;
                    var d = Coll(t.Name).FindById(t.Composite ? new BsonValue(DocumentMapper.CompositeId(q.K1, q.K2)) : new BsonValue(q.K1));
                    if (d != null) res.Rows.Add(t.Cols.Select(c => Get(d, t, c)).ToArray());
                    break;
                }
                case MKind.ItemRange:
                    foreach (var d in Coll(item.Name).Find(Query.Between("_id", q.K1, q.K2)))
                        res.Rows.Add(Row(d, item, "item_id", "name", "price", "rarity"));
                    res.Rows.Sort((a, b) => ((int)a[0]).CompareTo((int)b[0]));
                    break;
                case MKind.ItemFilter:
                    foreach (var r in FilterRows(q)) res.Rows.Add(new object[] { r[0], r[1], r[2], r[3], r[4], r[5] });
                    SortFilter(res.Rows, q);
                    break;
                case MKind.ItemEffects:
                {
                    var d = Coll(item.Name).FindById(q.K1);
                    if (d == null) break;
                    var link = MTables.Get("v2_item_effect_link"); var eff = MTables.Get("v2_effect_definition");
                    foreach (var l in Coll(link.Name).Find(Query.EQ("item_id", q.K1)))
                    {
                        var e = Coll(eff.Name).FindById((int)Get(l, link, link.Cols[1]));
                        if (e != null) res.Rows.Add(new object[] { Get(d, item, item.Cols[0]), Get(d, item, item.Cols[1]), Get(e, eff, eff.Cols[0]), Get(e, eff, eff.Cols[1]), Get(e, eff, eff.Cols[2]) });
                    }
                    res.Rows.Sort((a, b) => ((int)a[2]).CompareTo((int)b[2]));
                    break;
                }
                case MKind.QuestChain:
                {
                    var quest = MTables.Get("v2_quest_definition"); var rew = MTables.Get("v2_quest_reward"); var link = MTables.Get("v2_item_effect_link"); var eff = MTables.Get("v2_effect_definition");
                    var qd = Coll(quest.Name).FindById(q.K1);
                    if (qd == null) break;
                    foreach (var r in Coll(rew.Name).Find(Query.EQ("quest_id", q.K1)))
                    {
                        var idoc = Coll(item.Name).FindById((int)Get(r, rew, rew.Cols[1]));
                        if (idoc == null) continue;
                        object[] Base(BsonDocument e) => new object[] { Get(qd, quest, quest.Cols[0]), Get(qd, quest, quest.Cols[1]), Get(idoc, item, item.Cols[0]), Get(idoc, item, item.Cols[1]), Get(r, rew, rew.Cols[2]),
                            e == null ? null : Get(e, eff, eff.Cols[0]), e == null ? null : Get(e, eff, eff.Cols[1]), e == null ? null : Get(e, eff, eff.Cols[2]) };
                        var links = Coll(link.Name).Find(Query.EQ("item_id", (int)Get(idoc, item, item.Cols[0]))).ToList();
                        if (links.Count == 0) { res.Rows.Add(Base(null)); continue; }
                        foreach (var l in links) res.Rows.Add(Base(Coll(eff.Name).FindById((int)Get(l, link, link.Cols[1]))));
                    }
                    res.Rows.Sort((a, b) => { int c = ((int)a[2]).CompareTo((int)b[2]); return c != 0 ? c : a[5] == null ? (b[5] == null ? 0 : -1) : b[5] == null ? 1 : ((int)a[5]).CompareTo((int)b[5]); });
                    break;
                }
                case MKind.PriceScalar:
                {
                    var d = Coll(item.Name).FindById(q.K1);
                    if (d != null) res.Rows.Add(new[] { Get(d, item, item.Cols[item.ColIndex("price")]) });
                    break;
                }
                case MKind.Aggregate:
                {
                    long count = 0, sum = 0;
                    foreach (var r in FilterRows(q)) { count++; sum = checked(sum + (int)r[5]); }
                    res.Rows.Add(new object[] { count, count == 0 ? null : (object)sum });
                    break;
                }
            }
            return res;
        }

        IEnumerable<object[]> FilterRows(MQuery q)
        {
            var item = MTables.Get("v2_item_definition");
            var pred = Query.And(Query.EQ("item_type", q.ItemType), Query.GTE("rarity", q.MinRarity), Query.LTE("required_level", q.MaxLevel));
            foreach (var d in Coll(item.Name).Find(pred))
                yield return Row(d, item, "item_id", "name", "item_type", "rarity", "required_level", "price");
        }

        static void SortFilter(List<object[]> rows, MQuery q) => rows.Sort((a, b) =>
        {
            if (q.Order == MOrder.IdAsc) return ((int)a[0]).CompareTo((int)b[0]);
            int c = q.Order == MOrder.PriceAscIdAsc ? ((int)a[5]).CompareTo((int)b[5]) : ((int)b[5]).CompareTo((int)a[5]);
            return c != 0 ? c : ((int)a[0]).CompareTo((int)b[0]);
        });

        public string Plan(MQuery q) => q.Kind == MKind.Pk ? $"FindById({q.Table.Name})" : q.Kind == MKind.ItemRange ? "Find(Between(_id)) + C# 정렬" : q.Kind == MKind.ItemFilter || q.Kind == MKind.Aggregate ? "Find(EQ/GTE/LTE AND) 컬렉션 스캔 + C# 정렬·집계"
            : q.Kind == MKind.PriceScalar ? "FindById(v2_item_definition).price" : "FindById + Find(EQ 외래키 필드) 연쇄 탐색 + C# 행 조립·정렬";

        public List<string> IndexProfile()
        {
            var list = new List<string>();
            foreach (var ix in db.GetCollection("$indexes").FindAll())
                if (cols.ContainsKey(ix["collection"].AsString)) list.Add(ix["collection"].AsString + "." + ix["name"].AsString + " = " + ix["expression"].AsString);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public void Dispose() => db.Dispose();
    }

    /// <summary>9개 경로의 팩토리와 기존 Query/Benchmark 인프라 어댑터.</summary>
    public static class MasterEngines
    {
        public static readonly string[] EngineNames = { "SQLiteNative", "SQLiteORM", "LiteDB" };

        public static IMasterBackend Open(string engine, DataShape shape, string dbPath)
        {
            switch (engine)
            {
                case "SQLiteNative": return new SqliteNativeBackend(dbPath, shape);
                case "SQLiteORM": return new SqliteOrmBackend(dbPath, shape);
                case "LiteDB": return new LiteDbBackend(dbPath, shape);
            }
            throw new ArgumentException("알 수 없는 엔진 " + engine);
        }

        public static QuerySpec Spec(MQuery q) => new QuerySpec
        {
            V2Plan = q, OriginalSql = $"[V2:{q.Id}] {q.Label}", Table = q.Table?.Name ?? "v2_item_definition", Operation = QueryOperation.PrimaryKeyLookup,
        };
    }

    /// <summary>기존 IQueryBenchmarkSession 경계에 V2 백엔드를 연결한다. 검증과 측정은 같은 Run 경로의 실제 결과를 QueryResult로 돌려준다.</summary>
    public sealed class MasterQuerySession : IQueryBenchmarkSession
    {
        readonly IMasterBackend backend;
        public MasterQuerySession(IMasterBackend backend) { this.backend = backend; }
        public string FormatName => backend.Name;
        public double ConnectMs => backend.ConnectMs;

        public static QueryResult ToQueryResult(MResult r, MQuery q)
        {
            var qr = new QueryResult();
            foreach (var row in r.Rows)
            {
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                for (int k = 0; k < r.Cols.Length; k++) d[r.Cols[k].Name] = row[k];
                qr.Rows.Add(d);
            }
            if (q.Kind == MKind.PriceScalar && r.Rows.Count == 1) qr.ScalarValue = r.Rows[0][0];
            return qr;
        }

        QueryResult Run(QuerySpec spec)
        {
            var q = spec?.V2Plan as MQuery;
            if (q == null) return new QueryResult { IsSuccess = false, ErrorMessage = "V2Plan 없음" };
            try { return ToQueryResult(backend.Run(q), q); }
            catch (Exception ex) { return new QueryResult { IsSuccess = false, ErrorMessage = ex.GetType().Name + ": " + ex.Message }; }
        }

        public QueryResult ExecuteForVerification(QuerySpec query) => Run(query);
        public void Prepare(QuerySpec query) { backend.Prepare((MQuery)query.V2Plan); }
        public QueryResult ExecuteForMeasurement(QuerySpec query) => Run(query);
        public void Dispose() => backend.Dispose();
    }

    /// <summary>QueryResult → 엄격 비교용 MResult. 컬럼 집합이 기대와 정확히 같지 않으면(누락/추가/다른 별칭) 사유를 돌려준다.</summary>
    public static class MResultAdapter
    {
        public static string ToMResult(QueryResult qr, MQuery q, out MResult result)
        {
            result = null;
            if (qr == null || !qr.IsSuccess) return "쿼리 실패: " + qr?.ErrorMessage;
            var cols = q.OutputCols; var r = new MResult(cols);
            for (int i = 0; i < qr.Rows.Count; i++)
            {
                var d = qr.Rows[i];
                if (d.Count != cols.Length) return $"행 {i}: 컬럼 {d.Count}개 ≠ {cols.Length}개 ({string.Join(",", d.Keys)})";
                var row = new object[cols.Length];
                for (int k = 0; k < cols.Length; k++)
                    if (!d.TryGetValue(cols[k].Name, out row[k])) return $"행 {i}: 컬럼 '{cols[k].Name}' 누락";
                r.Rows.Add(row);
            }
            if (q.Kind == MKind.PriceScalar)
            {
                if (r.Rows.Count == 1 ? !Equals(qr.ScalarValue, r.Rows[0][0]) || qr.ScalarValue?.GetType() != r.Rows[0][0]?.GetType() : qr.ScalarValue != null) return "Scalar 불일치";
            }
            else if (qr.ScalarValue != null) return "의도하지 않은 Scalar 값";
            result = r;
            return null;
        }

        public static string Compare(QueryResult expected, QueryResult actual, MQuery q)
        {
            string e1 = ToMResult(expected, q, out var e), e2 = ToMResult(actual, q, out var a);
            if (e1 != null) return "기준: " + e1;
            if (e2 != null) return e2;
            return MStrict.Compare(e, a);
        }
    }
}
