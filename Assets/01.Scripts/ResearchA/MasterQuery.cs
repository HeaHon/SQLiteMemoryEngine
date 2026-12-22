using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchA
{
    public enum MType { Int32, Int64, Real, Text, Bool, Null, Variant }

    public sealed class MCol
    {
        public readonly string Name; public readonly MType Type; public readonly bool Nullable;
        public MCol(string name, MType type, bool nullable = false) { Name = name; Type = type; Nullable = nullable; }
    }

    /// <summary>V2 Master 한 테이블의 명시적 스키마: 컬럼·키·타입 + 기준 Master에서 행을 꺼내는 함수 + 셀에서 모델을 만드는 함수.</summary>
    public sealed class MTable
    {
        public string Name; public MCol[] Cols; public int[] Key; public DataComplexity Min;
        public Func<MasterData, IEnumerable<object[]>> Rows;
        public Action<MasterDataInput, object[]> Add;
        public bool Composite => Key.Length > 1;
        public int ColIndex(string name) => Array.FindIndex(Cols, c => c.Name == name);
    }

    /// <summary>A-01~09 공통 결과: 명시적 컬럼 스키마와 typed 셀(int, long, string, null).</summary>
    public sealed class MResult
    {
        public MCol[] Cols; public List<object[]> Rows = new List<object[]>();
        public MResult(params MCol[] cols) { Cols = cols; }
    }

    public static class MTables
    {
        static MCol I(string n) => new MCol(n, MType.Int32); static MCol T(string n) => new MCol(n, MType.Text);
        static object[] R(params object[] v) => v;
        const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;

        public static readonly MTable[] All =
        {
            new MTable { Name = "v2_character_definition", Min = C1, Key = new[] { 0 }, Cols = new[] { I("definition_id"), T("name"), I("entity_type"), I("base_hp"), I("base_mp"), I("base_attack"), I("base_defense") },
                Rows = m => m.CharacterDefinitions.Select(x => R(x.DefinitionId, x.Name, (int)x.EntityType, x.BaseHp, x.BaseMp, x.BaseAttack, x.BaseDefense)),
                Add = (m, c) => m.CharacterDefinitions.Add(new CharacterDefinition((int)c[0], (string)c[1], (EntityType)(int)c[2], (int)c[3], (int)c[4], (int)c[5], (int)c[6])) },
            new MTable { Name = "v2_item_definition", Min = C1, Key = new[] { 0 }, Cols = new[] { I("item_id"), T("name"), I("item_type"), I("rarity"), I("price"), I("required_level"), I("base_attack"), I("base_defense") },
                Rows = m => m.ItemDefinitions.Select(x => R(x.ItemId, x.Name, (int)x.ItemType, (int)x.Rarity, x.Price, x.RequiredLevel, x.BaseAttack, x.BaseDefense)),
                Add = (m, c) => m.ItemDefinitions.Add(new ItemDefinition((int)c[0], (string)c[1], (ItemType)(int)c[2], (ItemRarity)(int)c[3], (int)c[4], (int)c[5], (int)c[6], (int)c[7])) },
            new MTable { Name = "v2_zone_definition", Min = C1, Key = new[] { 0 }, Cols = new[] { I("zone_id"), T("name"), I("zone_type"), I("recommended_level") },
                Rows = m => m.ZoneDefinitions.Select(x => R(x.ZoneId, x.Name, (int)x.ZoneType, x.RecommendedLevel)),
                Add = (m, c) => m.ZoneDefinitions.Add(new ZoneDefinition((int)c[0], (string)c[1], (ZoneType)(int)c[2], (int)c[3])) },
            new MTable { Name = "v2_item_tag", Min = C2, Key = new[] { 0, 1 }, Cols = new[] { I("item_id"), I("tag_id") },
                Rows = m => m.ItemTags.Select(x => R(x.ItemId, (int)x.TagId)),
                Add = (m, c) => m.ItemTags.Add(new ItemTag((int)c[0], (ItemTagId)(int)c[1])) },
            new MTable { Name = "v2_status_definition", Min = C2, Key = new[] { 0 }, Cols = new[] { I("status_id"), I("status_type"), I("max_stacks"), I("default_duration") },
                Rows = m => m.StatusDefinitions.Select(x => R(x.StatusId, (int)x.StatusType, x.MaxStacks, x.DefaultDuration)),
                Add = (m, c) => m.StatusDefinitions.Add(new StatusDefinition((int)c[0], (StatusType)(int)c[1], (int)c[2], (int)c[3])) },
            new MTable { Name = "v2_effect_definition", Min = C2, Key = new[] { 0 }, Cols = new[] { I("effect_id"), I("effect_type"), I("value") },
                Rows = m => m.EffectDefinitions.Select(x => R(x.EffectId, (int)x.EffectType, x.Value)),
                Add = (m, c) => m.EffectDefinitions.Add(new EffectDefinition((int)c[0], (EffectType)(int)c[1], (int)c[2])) },
            new MTable { Name = "v2_item_effect_link", Min = C2, Key = new[] { 0, 1 }, Cols = new[] { I("item_id"), I("effect_id") },
                Rows = m => m.ItemEffectLinks.Select(x => R(x.ItemId, x.EffectId)),
                Add = (m, c) => m.ItemEffectLinks.Add(new ItemEffectLink((int)c[0], (int)c[1])) },
            new MTable { Name = "v2_skill_definition", Min = C3, Key = new[] { 0 }, Cols = new[] { I("skill_id"), T("name"), I("mp_cost"), I("cooldown"), I("target_type") },
                Rows = m => m.SkillDefinitions.Select(x => R(x.SkillId, x.Name, x.MpCost, x.Cooldown, (int)x.TargetType)),
                Add = (m, c) => m.SkillDefinitions.Add(new SkillDefinition((int)c[0], (string)c[1], (int)c[2], (int)c[3], (TargetType)(int)c[4])) },
            new MTable { Name = "v2_skill_effect_link", Min = C3, Key = new[] { 0, 1 }, Cols = new[] { I("skill_id"), I("effect_id") },
                Rows = m => m.SkillEffectLinks.Select(x => R(x.SkillId, x.EffectId)),
                Add = (m, c) => m.SkillEffectLinks.Add(new SkillEffectLink((int)c[0], (int)c[1])) },
            new MTable { Name = "v2_quest_definition", Min = C3, Key = new[] { 0 }, Cols = new[] { I("quest_id"), T("name"), I("quest_type"), I("required_progress") },
                Rows = m => m.QuestDefinitions.Select(x => R(x.QuestId, x.Name, (int)x.QuestType, x.RequiredProgress)),
                Add = (m, c) => m.QuestDefinitions.Add(new QuestDefinition((int)c[0], (string)c[1], (QuestType)(int)c[2], (int)c[3])) },
            new MTable { Name = "v2_quest_reward", Min = C3, Key = new[] { 0, 1 }, Cols = new[] { I("quest_id"), I("item_id"), I("quantity") },
                Rows = m => m.QuestRewards.Select(x => R(x.QuestId, x.ItemId, x.Quantity)),
                Add = (m, c) => m.QuestRewards.Add(new QuestReward((int)c[0], (int)c[1], (int)c[2])) },
            new MTable { Name = "v2_loot_table_entry", Min = C3, Key = new[] { 0, 1 }, Cols = new[] { I("loot_table_id"), I("item_id"), I("weight") },
                Rows = m => m.LootTableEntries.Select(x => R(x.LootTableId, x.ItemId, x.Weight)),
                Add = (m, c) => m.LootTableEntries.Add(new LootTableEntry((int)c[0], (int)c[1], (int)c[2])) },
        };

        public static MTable Get(string name) => All.First(t => t.Name == name);
    }

    public enum MKind { Pk, ItemRange, ItemFilter, ItemEffects, QuestChain, PriceScalar, Aggregate }
    public enum MOrder { IdAsc, PriceAscIdAsc, PriceDescIdAsc }

    /// <summary>논리 쿼리 계획 하나(A-02~09). 모든 엔진이 같은 계획을 실행한다. 값은 typed 파라미터로만 쓰이고 식별자는 스키마에서만 온다.</summary>
    public sealed class MQuery
    {
        public string Id, Label; public MKind Kind; public MTable Table;
        public int K1, K2;                                  // Pk 키, ItemRange 구간, 단일 키(ItemEffects/QuestChain/PriceScalar)
        public int ItemType, MinRarity, MaxLevel; public MOrder Order;   // ItemFilter/Aggregate
        public DataComplexity Min = DataComplexity.C1_Low;

        public static readonly MCol[] RangeCols = { new MCol("item_id", MType.Int32), new MCol("name", MType.Text), new MCol("price", MType.Int32), new MCol("rarity", MType.Int32) };
        public static readonly MCol[] FilterCols = { new MCol("item_id", MType.Int32), new MCol("name", MType.Text), new MCol("item_type", MType.Int32), new MCol("rarity", MType.Int32), new MCol("required_level", MType.Int32), new MCol("price", MType.Int32) };
        public static readonly MCol[] EffectCols = { new MCol("item_id", MType.Int32), new MCol("item_name", MType.Text), new MCol("effect_id", MType.Int32), new MCol("effect_type", MType.Int32), new MCol("effect_value", MType.Int32) };
        public static readonly MCol[] ChainCols = { new MCol("quest_id", MType.Int32), new MCol("quest_name", MType.Text), new MCol("item_id", MType.Int32), new MCol("item_name", MType.Text), new MCol("quantity", MType.Int32),
            new MCol("effect_id", MType.Int32, true), new MCol("effect_type", MType.Int32, true), new MCol("effect_value", MType.Int32, true) };
        public static readonly MCol[] PriceCols = { new MCol("price", MType.Int32) };
        public static readonly MCol[] AggCols = { new MCol("item_count", MType.Int64), new MCol("total_price", MType.Int64, true) };

        public MCol[] OutputCols => Kind == MKind.Pk ? Table.Cols : Kind == MKind.ItemRange ? RangeCols : Kind == MKind.ItemFilter ? FilterCols : Kind == MKind.ItemEffects ? EffectCols
            : Kind == MKind.QuestChain ? ChainCols : Kind == MKind.PriceScalar ? PriceCols : AggCols;
    }

    /// <summary>독립 C# 기준 구현. 검증된 Canonical Master의 LINQ 조회이며 SQL/BSON 경로의 결과를 재활용하지 않는다.</summary>
    public static class MReference
    {
        public static MResult Run(MasterData m, MQuery q)
        {
            var res = new MResult(q.OutputCols);
            switch (q.Kind)
            {
                case MKind.Pk:
                    foreach (var r in q.Table.Rows(m)) if (q.Table.Key.Length == 1 ? (int)r[q.Table.Key[0]] == q.K1 : (int)r[q.Table.Key[0]] == q.K1 && (int)r[q.Table.Key[1]] == q.K2) res.Rows.Add(r);
                    break;
                case MKind.ItemRange:
                    foreach (var i in m.ItemDefinitions.Where(x => x.ItemId >= q.K1 && x.ItemId <= q.K2).OrderBy(x => x.ItemId)) res.Rows.Add(new object[] { i.ItemId, i.Name, i.Price, (int)i.Rarity });
                    break;
                case MKind.ItemFilter:
                    foreach (var i in Filter(m, q)) res.Rows.Add(new object[] { i.ItemId, i.Name, (int)i.ItemType, (int)i.Rarity, i.RequiredLevel, i.Price });
                    break;
                case MKind.ItemEffects:
                {
                    var item = m.ItemDefinitions.FirstOrDefault(x => x.ItemId == q.K1);
                    if (item == null) break;
                    foreach (var l in m.ItemEffectLinks.Where(x => x.ItemId == item.ItemId))
                    {
                        var e = m.EffectDefinitions.FirstOrDefault(x => x.EffectId == l.EffectId);
                        if (e != null) res.Rows.Add(new object[] { item.ItemId, item.Name, e.EffectId, (int)e.EffectType, e.Value });
                    }
                    res.Rows.Sort((a, b) => ((int)a[2]).CompareTo((int)b[2]));
                    break;
                }
                case MKind.QuestChain:
                {
                    var quest = m.QuestDefinitions.FirstOrDefault(x => x.QuestId == q.K1);
                    if (quest == null) break;
                    foreach (var r in m.QuestRewards.Where(x => x.QuestId == quest.QuestId))
                    {
                        var item = m.ItemDefinitions.FirstOrDefault(x => x.ItemId == r.ItemId);
                        if (item == null) continue;
                        var links = m.ItemEffectLinks.Where(x => x.ItemId == item.ItemId).ToList();
                        if (links.Count == 0) { res.Rows.Add(new object[] { quest.QuestId, quest.Name, item.ItemId, item.Name, r.Quantity, null, null, null }); continue; }
                        foreach (var l in links)
                        {
                            var e = m.EffectDefinitions.FirstOrDefault(x => x.EffectId == l.EffectId);
                            if (e == null) res.Rows.Add(new object[] { quest.QuestId, quest.Name, item.ItemId, item.Name, r.Quantity, null, null, null });
                            else res.Rows.Add(new object[] { quest.QuestId, quest.Name, item.ItemId, item.Name, r.Quantity, e.EffectId, (int)e.EffectType, e.Value });
                        }
                    }
                    res.Rows.Sort((a, b) => { int c = ((int)a[2]).CompareTo((int)b[2]); if (c != 0) return c; return NullFirst(a[5], b[5]); });
                    break;
                }
                case MKind.PriceScalar:
                    foreach (var i in m.ItemDefinitions.Where(x => x.ItemId == q.K1)) res.Rows.Add(new object[] { i.Price });
                    break;
                case MKind.Aggregate:
                {
                    var rows = Filter(m, q).ToList(); long sum = 0;
                    foreach (var i in rows) sum = checked(sum + i.Price);
                    res.Rows.Add(new object[] { (long)rows.Count, rows.Count == 0 ? null : (object)sum });
                    break;
                }
            }
            return res;
        }

        static int NullFirst(object a, object b) => a == null ? (b == null ? 0 : -1) : b == null ? 1 : ((int)a).CompareTo((int)b);

        static IEnumerable<ItemDefinition> Filter(MasterData m, MQuery q)
        {
            var rows = m.ItemDefinitions.Where(x => (int)x.ItemType == q.ItemType && (int)x.Rarity >= q.MinRarity && x.RequiredLevel <= q.MaxLevel);
            if (q.Kind == MKind.Aggregate || q.Order == MOrder.IdAsc) return rows.OrderBy(x => x.ItemId);
            return q.Order == MOrder.PriceAscIdAsc ? rows.OrderBy(x => x.Price).ThenBy(x => x.ItemId) : rows.OrderByDescending(x => x.Price).ThenBy(x => x.ItemId);
        }
    }

    /// <summary>V2 엄격 비교: 성공 여부·컬럼 이름/타입·행 수·셀의 정확한 CLR 타입과 값·순서. 문자열↔숫자·Int32↔Int64·0↔false 변환을 허용하지 않는다.</summary>
    public static class MStrict
    {
        public static string Compare(MResult expected, MResult actual, string what = "")
        {
            if (actual == null) return $"{what}결과 없음";
            if (expected.Cols.Length != actual.Cols.Length) return $"{what}컬럼 수 {actual.Cols.Length} ≠ {expected.Cols.Length}";
            for (int c = 0; c < expected.Cols.Length; c++)
                if (expected.Cols[c].Name != actual.Cols[c].Name || expected.Cols[c].Type != actual.Cols[c].Type) return $"{what}컬럼 {c}: {actual.Cols[c].Name}:{actual.Cols[c].Type} ≠ {expected.Cols[c].Name}:{expected.Cols[c].Type}";
            if (expected.Rows.Count != actual.Rows.Count) return $"{what}행 수 {actual.Rows.Count} ≠ {expected.Rows.Count}";
            for (int r = 0; r < expected.Rows.Count; r++)
            {
                var e = expected.Rows[r]; var a = actual.Rows[r];
                if (e.Length != a.Length || a.Length != expected.Cols.Length) return $"{what}행 {r} 필드 수 불일치";
                for (int c = 0; c < e.Length; c++)
                {
                    if (e[c] == null || a[c] == null) { if (e[c] != a[c]) return $"{what}행 {r}.{expected.Cols[c].Name}: null 불일치 ({Show(a[c])} ≠ {Show(e[c])})"; continue; }
                    if (e[c].GetType() != a[c].GetType()) return $"{what}행 {r}.{expected.Cols[c].Name}: 타입 {a[c].GetType().Name} ≠ {e[c].GetType().Name}";
                    if (e[c] is string s ? !string.Equals(s, (string)a[c], StringComparison.Ordinal) : !e[c].Equals(a[c])) return $"{what}행 {r}.{expected.Cols[c].Name}: {Show(a[c])} ≠ {Show(e[c])}";
                }
            }
            return null;
        }

        static string Show(object o) => o == null ? "null" : $"{o.GetType().Name}:{o}";

        /// <summary>엄격 비교 자체 회귀: 의도적으로 틀린 결과가 모두 거부되는지 확인한다. 통과하지 못한 변조 이름 목록을 돌려준다.</summary>
        public static List<string> SelfCheck()
        {
            var cols = new[] { new MCol("a", MType.Int32), new MCol("b", MType.Text), new MCol("c", MType.Int64, true) };
            MResult Make(Action<MResult> f = null) { var r = new MResult(cols); r.Rows.Add(new object[] { 1, "x", 5L }); r.Rows.Add(new object[] { 2, "0", null }); f?.Invoke(r); return r; }
            var good = Make(); var survivors = new List<string>();
            void Need(string name, MResult bad) { if (Compare(good, bad) == null) survivors.Add(name); }
            if (Compare(good, Make()) != null) survivors.Add("동일 결과 거부됨");
            Need("컬럼 삭제", new MResult(cols.Take(2).ToArray()) { Rows = good.Rows.Select(r => r.Take(2).ToArray()).ToList() });
            Need("추가 컬럼", new MResult(cols.Concat(new[] { new MCol("d", MType.Int32) }).ToArray()) { Rows = good.Rows.Select(r => r.Concat(new object[] { 0 }).ToArray()).ToList() });
            Need("다른 별칭", Make(r => r.Cols = new[] { cols[0], new MCol("B", MType.Text), cols[2] }));
            Need("행 필드 누락", Make(r => r.Rows[1] = new object[] { 2, "0" }));
            Need("null→0", Make(r => r.Rows[1][2] = 0L));
            Need("Int32→Int64", Make(r => r.Rows[0][0] = 1L));
            Need("Int64→Double", Make(r => r.Rows[0][2] = 5.0));
            Need("문자열 0→숫자 0", Make(r => r.Rows[1][1] = 0));
            Need("문자열 0→false", Make(r => r.Rows[1][1] = false));
            Need("숫자 → bool", Make(r => r.Rows[0][0] = true));
            Need("값 변경", Make(r => r.Rows[0][1] = "X"));
            Need("Int64 손실(9007199254740993→Double)", Make(r => r.Rows[0][2] = (double)9007199254740993L));
            Need("정렬 뒤바뀜", Make(r => { var t = r.Rows[0]; r.Rows[0] = r.Rows[1]; r.Rows[1] = t; }));
            Need("중복 행", Make(r => r.Rows.Add(r.Rows[0])));
            Need("행 누락", Make(r => r.Rows.RemoveAt(1)));
            Need("빈 결과", new MResult(cols));
            var scalarGood = new MResult(new MCol("n", MType.Int64)); scalarGood.Rows.Add(new object[] { 0L });
            var scalarNull = new MResult(new MCol("n", MType.Int64, true)); scalarNull.Rows.Add(new object[] { null });
            if (Compare(scalarGood, scalarNull) == null) survivors.Add("scalar 0 vs null");
            return survivors;
        }
    }

    /// <summary>MasterHashV1: 활성 Master만 고정 빈 Runtime과 결합해 기존 Canonical 해시를 구한 뒤 도메인 태그와 함께 CanonicalHashWriter로 다시 해시한다 (Runtime 무관 지문).</summary>
    public static class MasterHash
    {
        public const string Tag = "SQLiteMemoryEngine.MasterState.V1";
        public static string Compute(DataComplexity complexity, MasterData master)
        {
            var empty = new RuntimeData(new WorldState(0L, 0, 0UL, 1, 1, 1));
            string canonical = CanonicalStateHash.Compute(new CanonicalDataSet(complexity, master, empty));
            using (var w = new CanonicalHashWriter()) { w.WriteString(Tag); w.WriteString(canonical); return w.FinishHex(); }
        }

        /// <summary>모델별 실제 건수. 비활성 모델도 실제 행을 세며 호출자가 0인지 확인한다.</summary>
        public static SortedDictionary<string, int> Counts(MasterData m) =>
            new SortedDictionary<string, int>(MTables.All.ToDictionary(t => t.Name, t => t.Rows(m).Count()), StringComparer.Ordinal);

        public static List<string> InactiveNotEmpty(MasterData m, DataComplexity complexity) =>
            MTables.All.Where(t => (int)complexity < (int)t.Min && t.Rows(m).Any()).Select(t => t.Name).ToList();
    }

    /// <summary>결정론적 입력 선택: 기준 Master에서 A-02~09 케이스를 만든다.</summary>
    public static class MCases
    {
        public static List<MQuery> Build(MasterData m, DataComplexity cx)
        {
            var list = new List<MQuery>();
            var ids = m.ItemDefinitions.Select(x => x.ItemId).OrderBy(x => x).ToArray();
            int maxItem = ids.Max();
            int mid = ids.Contains(2500) ? 2500 : ids[ids.Length / 2];
            MQuery Pk(string label, string table, int k1, int k2 = 0) { var t = MTables.Get(table); return new MQuery { Id = "A-02", Label = label, Kind = MKind.Pk, Table = t, K1 = k1, K2 = k2, Min = t.Min }; }
            list.Add(Pk("item 중간", "v2_item_definition", mid)); list.Add(Pk("item 없음", "v2_item_definition", maxItem + 1000));
            list.Add(Pk("character", "v2_character_definition", m.CharacterDefinitions.Min(x => x.DefinitionId))); list.Add(Pk("zone", "v2_zone_definition", m.ZoneDefinitions.Min(x => x.ZoneId)));
            if (cx >= DataComplexity.C2_Mid)
            {
                var tag = m.ItemTags.OrderBy(x => x.ItemId).ThenBy(x => (int)x.TagId).First(); var link = m.ItemEffectLinks.OrderBy(x => x.ItemId).ThenBy(x => x.EffectId).First();
                list.Add(Pk("item_tag 복합", "v2_item_tag", tag.ItemId, (int)tag.TagId)); list.Add(Pk("item_tag 복합 없음", "v2_item_tag", tag.ItemId, 9999));
                list.Add(Pk("item_effect_link 복합", "v2_item_effect_link", link.ItemId, link.EffectId)); list.Add(Pk("status", "v2_status_definition", m.StatusDefinitions.Min(x => x.StatusId)));
            }
            if (cx >= DataComplexity.C3_High)
            {
                list.Add(Pk("skill", "v2_skill_definition", m.SkillDefinitions.Min(x => x.SkillId))); list.Add(Pk("quest", "v2_quest_definition", m.QuestDefinitions.Min(x => x.QuestId)));
                var qr = m.QuestRewards.OrderBy(x => x.QuestId).ThenBy(x => x.ItemId).First(); list.Add(Pk("quest_reward 복합", "v2_quest_reward", qr.QuestId, qr.ItemId));
            }
            int lo = ids.Contains(100) ? 100 : ids[Math.Min(10, ids.Length - 1)]; int hi = lo + 19;
            MQuery Range(string label, int a, int b) => new MQuery { Id = "A-03", Label = label, Kind = MKind.ItemRange, K1 = a, K2 = b };
            list.Add(Range("[lo,lo+19]", lo, hi)); list.Add(Range("단건 구간", mid, mid)); list.Add(Range("빈 범위", maxItem + 10, maxItem + 20)); list.Add(Range("실제 경계 포함", ids[0], ids[Math.Min(5, ids.Length - 1)]));
            int weapon = (int)ItemType.Weapon, rare = (int)ItemRarity.Rare;
            MQuery Filter(string id, string label, MOrder o, int type, int rarity, int level, MKind kind = MKind.ItemFilter) => new MQuery { Id = id, Label = label, Kind = kind, ItemType = type, MinRarity = rarity, MaxLevel = level, Order = o };
            list.Add(Filter("A-04", "Weapon/Rare+/Lv<=40", MOrder.IdAsc, weapon, rare, 40)); list.Add(Filter("A-04", "0행 필터", MOrder.IdAsc, weapon, rare, -1));
            list.Add(Filter("A-05", "price ASC,id ASC", MOrder.PriceAscIdAsc, weapon, rare, 40)); list.Add(Filter("A-05", "price DESC,id ASC", MOrder.PriceDescIdAsc, weapon, rare, 40));
            list.Add(new MQuery { Id = "A-08", Label = "가격 단건", Kind = MKind.PriceScalar, K1 = mid }); list.Add(new MQuery { Id = "A-08", Label = "가격 없음", Kind = MKind.PriceScalar, K1 = maxItem + 1000 });
            list.Add(Filter("A-09", "집계", MOrder.IdAsc, weapon, rare, 40, MKind.Aggregate)); list.Add(Filter("A-09", "빈 집계", MOrder.IdAsc, weapon, rare, -1, MKind.Aggregate));
            if (cx >= DataComplexity.C2_Mid)
            {
                var linked = m.ItemEffectLinks.GroupBy(x => x.ItemId).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First().Key;
                var unlinked = ids.First(i => m.ItemEffectLinks.All(l => l.ItemId != i));
                MQuery Eff(string label, int item) => new MQuery { Id = "A-06", Label = label, Kind = MKind.ItemEffects, K1 = item, Min = DataComplexity.C2_Mid };
                list.Add(Eff("효과 다수", linked)); list.Add(Eff("효과 없음(0행)", unlinked)); list.Add(Eff("없는 아이템", maxItem + 1000));
            }
            if (cx >= DataComplexity.C3_High)
            {
                MQuery Chain(string label, int quest) => new MQuery { Id = "A-07", Label = label, Kind = MKind.QuestChain, K1 = quest, Min = DataComplexity.C3_High };
                var quests = m.QuestDefinitions.Select(x => x.QuestId).OrderBy(x => x).ToArray();
                list.Add(Chain("첫 퀘스트", quests[0])); list.Add(Chain("중간 퀘스트", quests[quests.Length / 2]));
                var withMissingEffect = quests.FirstOrDefault(q => m.QuestRewards.Where(r => r.QuestId == q).Any(r => m.ItemEffectLinks.All(l => l.ItemId != r.ItemId)));
                if (withMissingEffect != 0) list.Add(Chain("효과 없는 보상 포함(LEFT JOIN)", withMissingEffect));
                list.Add(Chain("없는 퀘스트", quests.Max() + 1000));
            }
            return list;
        }
    }
}
