using System;
using SQLiteMemoryEngine.ResearchData.Storage;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LiteDB;
using Newtonsoft.Json.Linq;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchA
{
    /// <summary>
    /// 소형 격리 fixture: 가격 동점, Int32 초과 합계, 끊어진 외래 키, 효과 없는 보상, 없는 키를 사람이 확정한 기대 행으로 고정한다.
    /// 기준 구현(MReference)과 실제 파일 경로(SQLite Relational/Document, LiteDB)를 모두 이 기대 행에 대조한다. 발행 Master는 변경하지 않는다.
    /// </summary>
    public static class MTiny
    {
        public const string Name = "MasterTinyFixtureV1";

        public static MasterData Master()
        {
            var m = new MasterDataInput();
            void Item(int id, string name, ItemType t, ItemRarity r, int price, int lvl) => m.ItemDefinitions.Add(new ItemDefinition(id, name, t, r, price, lvl, 1, 1));
            Item(1, "A", ItemType.Weapon, ItemRarity.Rare, 100, 10);
            Item(2, "B", ItemType.Weapon, ItemRarity.Rare, 100, 40);          // 가격 동점, 레벨 경계
            Item(3, "C", ItemType.Weapon, ItemRarity.Epic, 50, 41);           // 레벨 초과로 제외
            Item(4, "D", ItemType.Weapon, ItemRarity.Common, 10, 5);          // 희귀도 미달로 제외
            Item(5, "E", ItemType.Armor, ItemRarity.Rare, 2000000000, 10);    // 타입 불일치로 제외
            Item(6, "F", ItemType.Weapon, ItemRarity.Legendary, 2000000000, 1);
            Item(7, "G", ItemType.Weapon, ItemRarity.Rare, 2000000000, 40);   // 합계 4,000,000,200 > Int32.MaxValue
            m.EffectDefinitions.Add(new EffectDefinition(1, EffectType.AttackModifier, 5));
            m.EffectDefinitions.Add(new EffectDefinition(2, EffectType.DefenseModifier, 7));
            m.EffectDefinitions.Add(new EffectDefinition(3, EffectType.RestoreHp, 9));
            m.ItemEffectLinks.Add(new ItemEffectLink(1, 2)); m.ItemEffectLinks.Add(new ItemEffectLink(1, 1)); m.ItemEffectLinks.Add(new ItemEffectLink(2, 3));
            m.ItemEffectLinks.Add(new ItemEffectLink(6, 99));                  // 끊어진 FK(없는 effect)
            m.QuestDefinitions.Add(new QuestDefinition(1, "Q1", QuestType.Hunt, 5));
            m.QuestRewards.Add(new QuestReward(1, 1, 3)); m.QuestRewards.Add(new QuestReward(1, 5, 1)); m.QuestRewards.Add(new QuestReward(1, 6, 2));
            return new MasterData(m);
        }


        static MQuery Q(string id, string label, MKind kind, Action<MQuery> f) { var q = new MQuery { Id = id, Label = label, Kind = kind }; f(q); return q; }
        static MResult R(MCol[] cols, params object[][] rows) { var r = new MResult(cols); r.Rows.AddRange(rows); return r; }
        static object[] Row(params object[] v) => v;

        /// <summary>(쿼리, 사람이 확정한 기대 결과) 목록.</summary>
        public static List<(MQuery q, MResult want)> Cases()
        {
            int W = (int)ItemType.Weapon, Rare = (int)ItemRarity.Rare;
            var list = new List<(MQuery, MResult)>();
            list.Add((Q("A-05", "동점 price ASC,id ASC", MKind.ItemFilter, q => { q.ItemType = W; q.MinRarity = Rare; q.MaxLevel = 40; q.Order = MOrder.PriceAscIdAsc; }),
                R(MQuery.FilterCols, Row(1, "A", W, Rare, 10, 100), Row(2, "B", W, Rare, 40, 100), Row(6, "F", W, 5, 1, 2000000000), Row(7, "G", W, Rare, 40, 2000000000))));
            list.Add((Q("A-05", "동점 price DESC,id ASC", MKind.ItemFilter, q => { q.ItemType = W; q.MinRarity = Rare; q.MaxLevel = 40; q.Order = MOrder.PriceDescIdAsc; }),
                R(MQuery.FilterCols, Row(6, "F", W, 5, 1, 2000000000), Row(7, "G", W, Rare, 40, 2000000000), Row(1, "A", W, Rare, 10, 100), Row(2, "B", W, Rare, 40, 100))));
            list.Add((Q("A-09", "Int32 초과 합계", MKind.Aggregate, q => { q.ItemType = W; q.MinRarity = Rare; q.MaxLevel = 40; }), R(MQuery.AggCols, Row(4L, 4000000200L))));
            list.Add((Q("A-09", "빈 집계", MKind.Aggregate, q => { q.ItemType = W; q.MinRarity = Rare; q.MaxLevel = -1; }), R(MQuery.AggCols, Row(0L, null))));
            list.Add((Q("A-06", "효과 2개(effect_id 오름차순)", MKind.ItemEffects, q => { q.K1 = 1; }), R(MQuery.EffectCols, Row(1, "A", 1, 1, 5), Row(1, "A", 2, 2, 7))));
            list.Add((Q("A-06", "효과 없음", MKind.ItemEffects, q => { q.K1 = 5; }), R(MQuery.EffectCols)));
            list.Add((Q("A-06", "끊어진 FK는 inner join 0행", MKind.ItemEffects, q => { q.K1 = 6; }), R(MQuery.EffectCols)));
            list.Add((Q("A-07", "퀘스트1 (LEFT JOIN, 효과 없음/끊어진 FK null)", MKind.QuestChain, q => { q.K1 = 1; }),
                R(MQuery.ChainCols, Row(1, "Q1", 1, "A", 3, 1, 1, 5), Row(1, "Q1", 1, "A", 3, 2, 2, 7), Row(1, "Q1", 5, "E", 1, null, null, null), Row(1, "Q1", 6, "F", 2, null, null, null))));
            list.Add((Q("A-07", "없는 퀘스트", MKind.QuestChain, q => { q.K1 = 9; }), R(MQuery.ChainCols)));
            list.Add((Q("A-08", "가격 단건", MKind.PriceScalar, q => { q.K1 = 5; }), R(MQuery.PriceCols, Row(2000000000))));
            list.Add((Q("A-08", "없는 가격", MKind.PriceScalar, q => { q.K1 = 55; }), R(MQuery.PriceCols)));
            list.Add((Q("A-03", "닫힌 구간 [2,4]", MKind.ItemRange, q => { q.K1 = 2; q.K2 = 4; }), R(MQuery.RangeCols, Row(2, "B", 100, Rare), Row(3, "C", 50, (int)ItemRarity.Epic), Row(4, "D", 10, (int)ItemRarity.Common))));
            list.Add((Q("A-03", "단건 구간", MKind.ItemRange, q => { q.K1 = 7; q.K2 = 7; }), R(MQuery.RangeCols, Row(7, "G", 2000000000, Rare))));
            list.Add((Q("A-03", "빈 구간", MKind.ItemRange, q => { q.K1 = 100; q.K2 = 110; }), R(MQuery.RangeCols)));
            var link = MTables.Get("v2_item_effect_link");
            list.Add((Q("A-02", "복합 PK 존재", MKind.Pk, q => { q.Table = link; q.K1 = 1; q.K2 = 2; }), R(link.Cols, Row(1, 2))));
            list.Add((Q("A-02", "복합 PK 없음", MKind.Pk, q => { q.Table = link; q.K1 = 1; q.K2 = 3; }), R(link.Cols)));
            var item = MTables.Get("v2_item_definition");
            list.Add((Q("A-02", "단일 PK", MKind.Pk, q => { q.Table = item; q.K1 = 3; }), R(item.Cols, Row(3, "C", W, (int)ItemRarity.Epic, 50, 41, 1, 1))));
            return list;
        }

        /// <summary>기준 구현이 사람이 확정한 기대 행과 같은지(기준 구현 검증). 실패 목록.</summary>
        public static List<string> ReferenceCheck()
        {
            var errors = new List<string>(); var m = Master();
            foreach (var (q, want) in Cases()) { string d = MStrict.Compare(want, MReference.Run(m, q)); if (d != null) errors.Add($"{q.Id} {q.Label}: {d}"); }
            return errors;
        }

        // ---------------- 파일 작성 ----------------

        public static string Write(string dir, string kind)
        {
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "tiny_" + kind + (kind.StartsWith("SQLite") ? ".db" : ".litedb"));
            if (File.Exists(path)) File.Delete(path);
            var m = Master();
            if (kind == "SQLiteRelational")
            {
                using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
                    foreach (var t in MTables.All)
                    {
                        db.Execute($"CREATE TABLE {t.Name} (" + string.Join(", ", t.Cols.Select(c => c.Name + (c.Type == MType.Text ? " TEXT" : " INTEGER") + " NOT NULL")) + ", PRIMARY KEY (" + string.Join(",", t.Key.Select(k => t.Cols[k].Name)) + ")) STRICT");
                        foreach (var r in t.Rows(m)) db.Execute($"INSERT INTO {t.Name} VALUES ({string.Join(",", r.Select(_ => "?"))})", r);
                    }
            }
            else if (kind == "SQLiteDocument")
            {
                using (var db = new SQLiteConnection(path, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
                    foreach (var t in MTables.All)
                    {
                        db.Execute($"CREATE TABLE {t.Name} (document_id {(t.Composite ? "TEXT" : "INTEGER")} NOT NULL PRIMARY KEY, payload TEXT NOT NULL CHECK (json_valid(payload))) STRICT");
                        foreach (var r in t.Rows(m)) db.Execute($"INSERT INTO {t.Name} VALUES (?, ?)", Id(t, r), Payload(t, r).ToString(Newtonsoft.Json.Formatting.None));
                    }
            }
            else
            {
                using (var db = new LiteDatabase($"Filename={path};"))
                    foreach (var t in MTables.All)
                    {
                        var c = db.GetCollection(t.Name);
                        foreach (var r in t.Rows(m))
                        {
                            var d = new BsonDocument { ["_id"] = t.Composite ? new BsonValue((string)Id(t, r)) : new BsonValue((int)r[t.Key[0]]) };
                            for (int k = 0; k < t.Cols.Length; k++) if (t.Composite || k != t.Key[0]) d[t.Cols[k].Name] = r[k] is string s ? new BsonValue(s) : new BsonValue((int)r[k]);
                            c.Insert(d);
                        }
                    }
            }
            return path;
        }

        static object Id(MTable t, object[] r) => t.Composite ? (object)DocumentMapper.CompositeId(t.Key.Select(k => (int)r[k]).ToArray()) : (int)r[t.Key[0]];

        static JObject Payload(MTable t, object[] r)
        {
            var o = new JObject { ["_id"] = JToken.FromObject(Id(t, r)) };
            for (int k = 0; k < t.Cols.Length; k++) if (t.Composite || k != t.Key[0]) o[t.Cols[k].Name] = JToken.FromObject(r[k]);
            return o;
        }
    }

    /// <summary>엄격 비교 회귀: 변조 결과가 모두 거부돼야 하고, QueryResult 단계(누락 컬럼·추가 컬럼·일부 행 누락·Scalar)도 잡혀야 한다.</summary>
    public static class MStrictRegression
    {
        public static List<string> Run()
        {
            var errors = new List<string>();
            foreach (var s in MStrict.SelfCheck()) errors.Add("MStrict 변조 통과: " + s);
            errors.AddRange(MasterAttributeFixture.SelfCheck()); errors.AddRange(MasterAttributeFixture.RejectionCheck());
            errors.AddRange(MTiny.ReferenceCheck());

            // QueryResult 단계 (V2 세션이 돌려주는 형태)
            var q = new MQuery { Id = "A-04", Label = "회귀", Kind = MKind.ItemFilter };
            var good = MResultAdapter.Compare(Base(q), Base(q), q); if (good != null) errors.Add("동일 QueryResult 거부: " + good);
            void Need(string name, Action<QueryResult> mutate) { var bad = Base(q); mutate(bad); if (MResultAdapter.Compare(Base(q), bad, q) == null) errors.Add("QueryResult 변조 통과: " + name); }
            Need("필수 컬럼 삭제(전체 행)", r => r.Rows.ForEach(x => x.Remove("price")));
            Need("일부 행에서만 컬럼 누락", r => r.Rows[1].Remove("name"));
            Need("추가 컬럼", r => r.Rows[0]["extra"] = 1);
            Need("다른 별칭", r => { var v = r.Rows[0]["price"]; r.Rows[0].Remove("price"); r.Rows[0]["Price"] = v; });
            Need("null↔값", r => r.Rows[0]["name"] = null);
            Need("Int32→Int64", r => r.Rows[0]["price"] = 100L);
            Need("숫자→문자열", r => r.Rows[0]["price"] = "100");
            Need("bool↔0", r => r.Rows[0]["price"] = true);
            Need("Double 변환", r => r.Rows[0]["price"] = 100.0);
            Need("정렬 뒤바뀜", r => { var t = r.Rows[0]; r.Rows[0] = r.Rows[1]; r.Rows[1] = t; });
            Need("중복 행", r => r.Rows.Add(new Dictionary<string, object>(r.Rows[0])));
            Need("행 누락", r => r.Rows.RemoveAt(0));
            Need("실패 상태", r => { r.IsSuccess = false; r.ErrorMessage = "x"; });
            Need("의도하지 않은 Scalar", r => r.ScalarValue = 1);
            var price = new MQuery { Id = "A-08", Label = "회귀", Kind = MKind.PriceScalar };
            QueryResult P(object scalar, bool row) { var r = new QueryResult(); if (row) r.Rows.Add(new Dictionary<string, object> { ["price"] = 5 }); r.ScalarValue = scalar; return r; }
            if (MResultAdapter.Compare(P(5, true), P(5, true), price) != null) errors.Add("A-08 정상 거부");
            if (MResultAdapter.Compare(P(5, true), P(null, true), price) == null) errors.Add("A-08 Scalar 누락 통과");
            if (MResultAdapter.Compare(P(5, true), P(5L, true), price) == null) errors.Add("A-08 Scalar Int64 통과");
            if (MResultAdapter.Compare(P(null, false), P(0, false), price) == null) errors.Add("A-08 0행에 Scalar 통과");
            var agg = new MQuery { Id = "A-09", Label = "회귀", Kind = MKind.Aggregate };
            QueryResult A(object count, object sum) { var r = new QueryResult(); r.Rows.Add(new Dictionary<string, object> { ["item_count"] = count, ["total_price"] = sum }); return r; }
            if (MResultAdapter.Compare(A(0L, null), A(0L, null), agg) != null) errors.Add("A-09 빈 집계 정상 거부");
            if (MResultAdapter.Compare(A(0L, null), A(0L, 0L), agg) == null) errors.Add("A-09 null SUM과 0 구분 실패");
            if (MResultAdapter.Compare(A(3L, 9L), A(3, 9L), agg) == null) errors.Add("A-09 Count Int32 통과");
            if (MResultAdapter.Compare(A(3L, 9L), A(3L, 9), agg) == null) errors.Add("A-09 Sum Int32 통과");
            return errors;
        }

        static QueryResult Base(MQuery q)
        {
            var r = new MResult(q.OutputCols);
            r.Rows.Add(new object[] { 1, "A", 1, 3, 10, 100 }); r.Rows.Add(new object[] { 2, "B", 1, 3, 40, 100 });
            return MasterQuerySession.ToQueryResult(r, q);
        }
    }

    /// <summary>검증 불일치 샘플을 유효 성능 통계에서 분리하는 판정 (BenchmarkTestManager와 같은 상태 문자열을 쓴다).</summary>
    public static class MMeasureGate
    {
        /// <summary>정합성 불일치 → "VerificationFailed", 측정 실패 → "MeasurementFailed", 둘 다 정상 → "Success".</summary>
        public static string Status(bool verificationPassed, bool measurementOk) =>
            !verificationPassed ? BenchmarkLogger.QueryStatusFor(false) : measurementOk ? BenchmarkLogger.QueryStatusFor(true) : "MeasurementFailed";

        public static bool CountsInValidAggregate(string status) => status == "Success";
    }

    /// <summary>의도적으로 틀린 값을 내는 가짜 비교군(검증 실패가 측정에서 제외되는지 확인용).</summary>
    public sealed class FakeWrongBackend : IMasterBackend
    {
        readonly IMasterBackend inner; readonly string mode; readonly int failOnCall; int calls;
        public FakeWrongBackend(IMasterBackend inner, string mode, int failOnCall = 1) { this.inner = inner; this.mode = mode; this.failOnCall = failOnCall; }
        public string Name => "FAKE-" + mode + "(" + inner.Name + ")"; public double ConnectMs => inner.ConnectMs;
        public void Prepare(MQuery q) => inner.Prepare(q);
        public string Plan(MQuery q) => inner.Plan(q);
        public List<string> IndexProfile() => inner.IndexProfile();
        public void Dispose() => inner.Dispose();
        public MResult Run(MQuery q)
        {
            var r = inner.Run(q);
            if (++calls != failOnCall && failOnCall != 1) return r;
            if (r.Rows.Count == 0) return r;
            if (mode == "value") { for (int k = 0; k < r.Cols.Length; k++) if (r.Cols[k].Type == MType.Int32 && r.Rows[0][k] is int v) { r.Rows[0][k] = v + 1; break; } }
            else if (mode == "order" && r.Rows.Count > 1) r.Rows.Reverse();
            else if (mode == "type") { for (int k = 0; k < r.Cols.Length; k++) if (r.Cols[k].Type == MType.Int32 && r.Rows[0][k] is int v) { r.Rows[0][k] = (long)v; break; } }
            else if (mode == "drop") r.Rows.RemoveAt(r.Rows.Count - 1);
            return r;
        }
    }
}
