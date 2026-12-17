using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using SQLiteMemoryEngine.ResearchData.Canonical;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Phase 1 Canonical 모델 검증. 하드코딩 fixture만 사용하며 씬·StreamingAssets에 접근하지 않는다.
/// 실행: Unity -batchmode -nographics -projectPath <repo> -executeMethod ResearchDataValidation.RunPhase1 -logFile <log>
/// </summary>
public static class ResearchDataValidation
{
    // ---------------- Fixture ----------------

    sealed class Fixture
    {
        public DataComplexity Complexity;
        public MasterDataInput Master = new MasterDataInput();
        public RuntimeData Runtime;
        public CanonicalDataSet Build() => new CanonicalDataSet(Complexity, new MasterData(Master), Runtime);

        public EntityState Entity(int id) => Runtime.Entities.First(e => e.EntityId == id);
        public InventoryEntry Inv(int id) => Runtime.Inventory.First(e => e.InstanceId == id);
    }

    // 호출마다 독립 객체를 새로 만든다. C2는 C1 행 위에, C3는 C2 행 위에 누적한다.
    static Fixture NewFixture(DataComplexity c)
    {
        var f = new Fixture { Complexity = c };
        var m = f.Master;
        var r = f.Runtime = new RuntimeData(new WorldState(10L, 2, 0x8000_0000_0000_0001UL, 3, 104, 203));

        m.CharacterDefinitions.Add(new CharacterDefinition(11, "Hero", EntityType.Hero, 100, 40, 12, 8));
        m.CharacterDefinitions.Add(new CharacterDefinition(12, "Wolf", EntityType.Monster, 80, 0, 9, 3));
        m.ItemDefinitions.Add(new ItemDefinition(501, "Sword", ItemType.Weapon, ItemRarity.Rare, 100, 1, 5, 0));
        m.ItemDefinitions.Add(new ItemDefinition(502, "Armor", ItemType.Armor, ItemRarity.Common, 80, 1, 0, 4));
        m.ItemDefinitions.Add(new ItemDefinition(503, "Potion", ItemType.Consumable, ItemRarity.Common, 10, 1, 0, 0));
        m.ZoneDefinitions.Add(new ZoneDefinition(1, "Camp", ZoneType.Town, 1));
        m.ZoneDefinitions.Add(new ZoneDefinition(2, "Field", ZoneType.Field, 1));
        r.Entities.Add(new EntityState(1, 11, EntityType.Hero, 3, 75, 100, 20, 40, 12, 8, true));
        r.Entities.Add(new EntityState(2, 12, EntityType.Monster, 2, 0, 80, 0, 0, 9, 3, false));
        r.Transforms.Add(new TransformState(1, 1, 1.5f, -2f, 0f));
        r.Transforms.Add(new TransformState(2, 2, -4f, 0f, 3f));
        if (c < DataComplexity.C2_Mid) return f;

        m.ItemTags.Add(new ItemTag(501, ItemTagId.Offensive));
        m.ItemTags.Add(new ItemTag(502, ItemTagId.Defensive));
        m.ItemTags.Add(new ItemTag(503, ItemTagId.Recovery));
        m.StatusDefinitions.Add(new StatusDefinition(21, StatusType.Poison, 3, 6));
        m.EffectDefinitions.Add(new EffectDefinition(31, EffectType.AttackModifier, 5));
        m.EffectDefinitions.Add(new EffectDefinition(32, EffectType.RestoreHp, 20));
        m.ItemEffectLinks.Add(new ItemEffectLink(501, 31));
        m.ItemEffectLinks.Add(new ItemEffectLink(503, 32));
        r.Inventory.Add(new InventoryEntry(101, 1, 501, 1, 90));
        r.Inventory.Add(new InventoryEntry(102, 1, 502, 1, 100));
        r.Inventory.Add(new InventoryEntry(103, 1, 503, 2, 0));
        r.Equipment.Add(new EquipmentState(1, SlotType.MainHand, 101));
        r.Equipment.Add(new EquipmentState(1, SlotType.Body, 102));
        r.Statuses.Add(new StatusInstance(201, 1, 21, 1, 4));
        r.Statuses.Add(new StatusInstance(202, 1, 21, 2, 2));
        if (c < DataComplexity.C3_High) return f;

        m.SkillDefinitions.Add(new SkillDefinition(41, "Strike", 5, 8, TargetType.SingleEntity));
        m.SkillEffectLinks.Add(new SkillEffectLink(41, 31));
        m.QuestDefinitions.Add(new QuestDefinition(61, "Hunt", QuestType.Hunt, 3));
        m.QuestRewards.Add(new QuestReward(61, 503, 2));
        m.LootTableEntries.Add(new LootTableEntry(71, 501, 1));
        m.LootTableEntries.Add(new LootTableEntry(71, 503, 4));
        r.Skills.Add(new SkillState(1, 41, 0));
        r.Quests.Add(new QuestState(1, 61, 2, QuestProgressState.InProgress));
        r.Relations.Add(new EntityRelation(1, 2, RelationType.Enemy));
        r.Relations.Add(new EntityRelation(2, 1, RelationType.Enemy));
        r.PartyMembers.Add(new PartyMember(81, 1, PartyRole.Leader));
        r.PartyMembers.Add(new PartyMember(81, 2, PartyRole.Member));
        r.Attributes.Add(new EntityAttribute(1, 1, AttributeValueType.Integer, 3_000_000_000L, 0d, null));
        r.Attributes.Add(new EntityAttribute(1, 2, AttributeValueType.Real, 0L, 0.125d, null));
        r.Attributes.Add(new EntityAttribute(1, 3, AttributeValueType.Text, 0L, 0d, ""));
        r.Attributes.Add(new EntityAttribute(1, 4, AttributeValueType.Boolean, 0L, 0d, null));
        r.Attributes.Add(new EntityAttribute(2, 5, AttributeValueType.Integer, 71L, 0d, null));
        return f;
    }

    /// <summary>Phase 3 저장소 왕복 테스트가 같은 수동 fixture를 직접 사용하기 위한 접근자. 호출마다 독립 객체다.</summary>
    internal static CanonicalDataSet BuildFixture(DataComplexity c) => NewFixture(c).Build();

    const DataComplexity C1 = DataComplexity.C1_Low, C2 = DataComplexity.C2_Mid, C3 = DataComplexity.C3_High;

    // ---------------- Runner ----------------

    static int passed, failed;
    static readonly StringBuilder log = new StringBuilder();

    public static void RunPhase1()
    {
        int exitCode;
        try
        {
            passed = failed = 0;
            log.Clear();
            RunPositive();
            RunNegative();
            RunIsolation();
            log.AppendLine($"[Phase1] 결과: 통과 {passed}, 실패 {failed}");
            exitCode = failed == 0 ? 0 : 1;
            Debug.Log(log.ToString());
        }
        catch (Exception ex)
        {
            Debug.LogError(log + "\n[Phase1] 예상 밖 예외: " + ex);
            exitCode = 2;
        }
        if (Application.isBatchMode) EditorApplication.Exit(exitCode);
    }

    static void Check(string name, bool ok, string detail = null)
    {
        if (ok) passed++; else failed++;
        log.AppendLine($"  {(ok ? "PASS" : "FAIL")} {name}{(ok || detail == null ? "" : " — " + detail)}");
    }

    static string Issues(List<ValidationIssue> issues) => issues.Count == 0 ? "(없음)" : string.Join("; ", issues);

    // ---------------- 양성 ----------------

    static void RunPositive()
    {
        log.AppendLine("[Phase1] 양성 fixture");
        var expected = new Dictionary<DataComplexity, (int master, int runtime)> { [C1] = (7, 5), [C2] = (15, 12), [C3] = (21, 23) };
        var sets = new Dictionary<DataComplexity, CanonicalDataSet>();
        foreach (var c in new[] { C1, C2, C3 })
        {
            var ds = sets[c] = NewFixture(c).Build();
            var issues = CanonicalStateValidator.Validate(ds);
            Check($"{c} 검증 이슈 없음", issues.Count == 0, Issues(issues));
            Check($"{c} 건수 Master/Runtime = {expected[c].master}/{expected[c].runtime}",
                ds.Master.TotalCount == expected[c].master && ds.Runtime.TotalCount == expected[c].runtime,
                $"실제 {ds.Master.TotalCount}/{ds.Runtime.TotalCount}");
            Check($"{c} SchemaVersion=2", CanonicalDataSet.SchemaVersion == 2);
            CheckFixtureKeys(ds);
        }

        // 하위 단계 부분의 모든 값 보존
        Check("C2의 C1 부분 값 일치", DumpC1(sets[C2]) == DumpC1(sets[C1]));
        Check("C3의 C1 부분 값 일치", DumpC1(sets[C3]) == DumpC1(sets[C1]));
        Check("C3의 C2 부분 값 일치", DumpC2(sets[C3]) == DumpC2(sets[C2]));

        var c3 = sets[C3];
        Check("RandomState 최상위 비트 보존", c3.Runtime.World.RandomState == 0x8000_0000_0000_0001UL && (c3.Runtime.World.RandomState >> 63) == 1);
        Check("Integer 속성 64비트 값", c3.Runtime.Attributes.Any(a => a.AttributeId == 1 && a.IntValue == 3_000_000_000L));
        Check("Text 속성 빈 문자열", c3.Runtime.Attributes.Any(a => a.AttributeId == 3 && a.TextValue == ""));
        Check("Boolean 속성 false(0)", c3.Runtime.Attributes.Any(a => a.AttributeId == 4 && a.ValueType == AttributeValueType.Boolean && a.IntValue == 0));
        Check("HP 0 사망 엔티티", c3.Runtime.Entities.Any(e => e.EntityId == 2 && e.CurrentHp == 0 && !e.IsAlive));
        Check("Poison 합 정확히 3", c3.Runtime.Statuses.Where(s => s.EntityId == 1 && s.StatusId == 21).Sum(s => s.Stacks) == 3);

        // 같은 사람이 같은 ItemId를 다른 인스턴스로 보유하는 것은 허용
        ExpectValid("동일 ItemId 다중 인스턴스 허용", C2, f =>
        {
            f.Runtime.Inventory.Add(new InventoryEntry(104, 1, 501, 1, 100));
            f.Runtime.World.NextInventoryInstanceId = 105;
        });
        ExpectValid("C1 빈 Inventory/Status의 다음 ID 1 허용", C1, f =>
        {
            f.Runtime.World.NextInventoryInstanceId = 1;
            f.Runtime.World.NextStatusInstanceId = 1;
        });
    }

    static void CheckFixtureKeys(CanonicalDataSet data)
    {
        var complexity = data.Complexity;
        var master = data.Master;
        var runtime = data.Runtime;

        CheckKeys(complexity, C1, master.CharacterDefinitions, row => row.DefinitionId, 11, 12);
        CheckKeys(complexity, C1, master.ItemDefinitions, row => row.ItemId, 501, 502, 503);
        CheckKeys(complexity, C1, master.ZoneDefinitions, row => row.ZoneId, 1, 2);
        CheckKeys(complexity, C1, runtime.Entities, row => row.EntityId, 1, 2);
        CheckKeys(complexity, C1, runtime.Transforms, row => row.EntityId, 1, 2);
        Check($"{complexity} {nameof(WorldState)} 단일 상태", runtime.World != null);

        CheckKeys(complexity, C2, master.ItemTags, row => (row.ItemId, row.TagId),
            (501, ItemTagId.Offensive), (502, ItemTagId.Defensive), (503, ItemTagId.Recovery));
        CheckKeys(complexity, C2, master.StatusDefinitions, row => row.StatusId, 21);
        CheckKeys(complexity, C2, master.EffectDefinitions, row => row.EffectId, 31, 32);
        CheckKeys(complexity, C2, master.ItemEffectLinks, row => (row.ItemId, row.EffectId), (501, 31), (503, 32));
        CheckKeys(complexity, C2, runtime.Inventory, row => row.InstanceId, 101, 102, 103);
        CheckKeys(complexity, C2, runtime.Equipment, row => (row.EntityId, row.SlotType),
            (1, SlotType.MainHand), (1, SlotType.Body));
        CheckKeys(complexity, C2, runtime.Statuses, row => row.InstanceId, 201, 202);

        CheckKeys(complexity, C3, master.SkillDefinitions, row => row.SkillId, 41);
        CheckKeys(complexity, C3, master.SkillEffectLinks, row => (row.SkillId, row.EffectId), (41, 31));
        CheckKeys(complexity, C3, master.QuestDefinitions, row => row.QuestId, 61);
        CheckKeys(complexity, C3, master.QuestRewards, row => (row.QuestId, row.ItemId), (61, 503));
        CheckKeys(complexity, C3, master.LootTableEntries, row => (row.LootTableId, row.ItemId), (71, 501), (71, 503));
        CheckKeys(complexity, C3, runtime.Skills, row => (row.EntityId, row.SkillId), (1, 41));
        CheckKeys(complexity, C3, runtime.Quests, row => (row.EntityId, row.QuestId), (1, 61));
        CheckKeys(complexity, C3, runtime.Relations, row => (row.SourceId, row.TargetId, row.RelationType),
            (1, 2, RelationType.Enemy), (2, 1, RelationType.Enemy));
        CheckKeys(complexity, C3, runtime.PartyMembers, row => (row.PartyId, row.EntityId), (81, 1), (81, 2));
        CheckKeys(complexity, C3, runtime.Attributes, row => (row.EntityId, row.AttributeId),
            (1, 1), (1, 2), (1, 3), (1, 4), (2, 5));
    }

    static void CheckKeys<T, TKey>(DataComplexity complexity, DataComplexity introducedAt,
        IEnumerable<T> rows, Func<T, TKey> selectKey, params TKey[] expectedKeys)
    {
        var expected = complexity < introducedAt ? Array.Empty<TKey>() : expectedKeys.OrderBy(key => key).ToArray();
        var actual = rows.Select(selectKey).OrderBy(key => key).ToArray();
        Check($"{complexity} {typeof(T).Name} 키", actual.SequenceEqual(expected),
            $"기대 [{string.Join(", ", expected)}], 실제 [{string.Join(", ", actual)}]");
    }

    static string DumpC1(CanonicalDataSet d) => Dump(
        d.Master.CharacterDefinitions, d.Master.ItemDefinitions, d.Master.ZoneDefinitions,
        d.Runtime.Entities, d.Runtime.Transforms, new[] { d.Runtime.World });

    static string DumpC2(CanonicalDataSet d) => DumpC1(d) + Dump(
        d.Master.ItemTags, d.Master.StatusDefinitions, d.Master.EffectDefinitions, d.Master.ItemEffectLinks,
        d.Runtime.Inventory, d.Runtime.Equipment, d.Runtime.Statuses);

    // 모든 public 필드·프로퍼티 값을 정확한 문자열로 직렬화해 비교한다.
    static string Dump(params System.Collections.IEnumerable[] lists)
    {
        var sb = new StringBuilder();
        foreach (var list in lists)
        {
            foreach (var row in list)
            {
                var t = row.GetType();
                sb.Append(t.Name).Append('{');
                foreach (var fi in t.GetFields(BindingFlags.Public | BindingFlags.Instance).OrderBy(x => x.Name))
                    sb.Append(fi.Name).Append('=').Append(Fmt(fi.GetValue(row))).Append(',');
                foreach (var pi in t.GetProperties(BindingFlags.Public | BindingFlags.Instance).OrderBy(x => x.Name))
                    sb.Append(pi.Name).Append('=').Append(Fmt(pi.GetValue(row))).Append(',');
                sb.Append("}\n");
            }
            sb.Append("--\n");
        }
        return sb.ToString();
    }

    static string Fmt(object v) =>
        v == null ? "null"
        : v is float f ? f.ToString("R", CultureInfo.InvariantCulture)
        : v is double d ? d.ToString("R", CultureInfo.InvariantCulture)
        : v is string s ? "\"" + s + "\""
        : Convert.ToString(v, CultureInfo.InvariantCulture);

    // ---------------- 음성 ----------------

    static void ExpectValid(string name, DataComplexity c, Action<Fixture> edit)
    {
        var f = NewFixture(c);
        edit(f);
        var issues = CanonicalStateValidator.Validate(f.Build());
        Check(name, issues.Count == 0, Issues(issues));
    }

    static void Expect(string name, DataComplexity c, Action<Fixture> edit, params (ValidationRule rule, string kind)[] expected)
    {
        var f = NewFixture(c);
        edit(f);
        var issues = CanonicalStateValidator.Validate(f.Build());
        var missing = expected.Where(e => !issues.Any(i => i.Rule == e.rule && i.Kind == e.kind)).ToList();
        Check(name, missing.Count == 0,
            $"누락 [{string.Join(", ", missing.Select(e => $"{e.rule}/{e.kind}"))}], 실제: {Issues(issues)}");
    }

    static (ValidationRule, string) R(ValidationRule rule, string kind) => (rule, kind);

    static void RunNegative()
    {
        log.AppendLine("[Phase1] 음성 fixture");
        const string Ent = nameof(EntityState), Tr = nameof(TransformState), Inv = nameof(InventoryEntry),
            Eq = nameof(EquipmentState), St = nameof(StatusInstance), Qs = nameof(QuestState),
            Attr = nameof(EntityAttribute), World = nameof(WorldState);
        var V = ValidationRule.ValueRange;

        // 복잡도·키
        Expect("C1에 Inventory → 복잡도", C1, f => f.Runtime.Inventory.Add(new InventoryEntry(101, 1, 501, 1, 90)), R(ValidationRule.Complexity, Inv));
        Expect("C2에 SkillDefinition → 복잡도", C2, f => f.Master.SkillDefinitions.Add(new SkillDefinition(41, "Strike", 5, 8, TargetType.SingleEntity)), R(ValidationRule.Complexity, nameof(SkillDefinition)));
        Expect("중복 Entity 1", C1, f => f.Runtime.Entities.Add(new EntityState(1, 11, EntityType.Hero, 3, 75, 100, 20, 40, 12, 8, true)), R(ValidationRule.DuplicateKey, Ent));
        Expect("중복 ItemTag (501, Offensive)", C2, f => f.Master.ItemTags.Add(new ItemTag(501, ItemTagId.Offensive)), R(ValidationRule.DuplicateKey, nameof(ItemTag)));
        Expect("중복 슬롯 (1, MainHand)", C2, f => f.Runtime.Equipment.Add(new EquipmentState(1, SlotType.MainHand, 101)), R(ValidationRule.DuplicateKey, Eq));
        Expect("null 레코드", C1, f => f.Runtime.Entities.Add(null), R(ValidationRule.NullRecord, Ent));

        // FK·카디널리티
        Expect("DefinitionId 999", C1, f => f.Entity(1).DefinitionId = 999, R(ValidationRule.MissingReference, Ent));
        Expect("Transform 1 제거", C1, f => f.Runtime.Transforms.RemoveAll(t => t.EntityId == 1), R(ValidationRule.TransformCardinality, Tr));
        Expect("Transform 2 ZoneId 999", C1, f => f.Runtime.Transforms.First(t => t.EntityId == 2).ZoneId = 999, R(ValidationRule.MissingReference, Tr));
        Expect("ItemEffectLink EffectId 999", C2, f =>
        {
            f.Master.ItemEffectLinks.RemoveAll(l => l.ItemId == 501);
            f.Master.ItemEffectLinks.Add(new ItemEffectLink(501, 999));
        }, R(ValidationRule.MissingReference, nameof(ItemEffectLink)));

        // 타입·스탯
        Expect("EntityType 정의 불일치", C1, f => f.Entity(1).EntityType = EntityType.Monster, R(ValidationRule.EntityTypeMismatch, Ent));
        Expect("EntityType 99", C1, f => f.Entity(1).EntityType = (EntityType)99, R(ValidationRule.InvalidEnum, Ent));
        Expect("HP -1", C1, f => f.Entity(1).CurrentHp = -1, R(ValidationRule.HpRange, Ent));
        Expect("HP > MaxHp", C1, f => f.Entity(1).CurrentHp = 101, R(ValidationRule.HpRange, Ent));
        Expect("MP > MaxMp", C1, f => f.Entity(1).CurrentMp = 41, R(ValidationRule.MpRange, Ent));
        Expect("사망 플래그 불일치", C1, f => f.Entity(2).IsAlive = true, R(ValidationRule.AliveMismatch, Ent));
        Expect("좌표 NaN", C1, f => f.Runtime.Transforms[0].PosX = float.NaN, R(ValidationRule.NonFinite, Tr));
        Expect("좌표 Infinity", C1, f => f.Runtime.Transforms[0].PosY = float.PositiveInfinity, R(ValidationRule.NonFinite, Tr));

        // 인벤토리·장비
        Expect("Inventory 103 수량 0", C2, f => f.Inv(103).Quantity = 0, R(V, Inv));
        Expect("Inventory 103 수량 -1", C2, f => f.Inv(103).Quantity = -1, R(V, Inv));
        Expect("Inventory 103 내구도 101", C2, f => f.Inv(103).Durability = 101, R(V, Inv));
        Expect("Inventory 101 Owner → 2", C2, f => f.Inv(101).OwnerId = 2, R(ValidationRule.EquipmentOwner, Eq));
        Expect("Inventory 101 삭제, 장비 잔존", C2, f => f.Runtime.Inventory.RemoveAll(i => i.InstanceId == 101), R(ValidationRule.MissingReference, Eq));
        Expect("Body 제거 후 MainHand=102 → 슬롯", C2, f =>
        {
            f.Runtime.Equipment.RemoveAll(e => e.SlotType == SlotType.Body);
            f.Runtime.Equipment.First(e => e.SlotType == SlotType.MainHand).InstanceId = 102;
        }, R(ValidationRule.EquipmentSlotItem, Eq));
        Expect("Body 유지, MainHand=102 → 슬롯+중복 장착", C2, f =>
            f.Runtime.Equipment.First(e => e.SlotType == SlotType.MainHand).InstanceId = 102,
            R(ValidationRule.EquipmentSlotItem, Eq), R(ValidationRule.DuplicateEquip, Eq));

        // 상태이상·퀘스트
        Expect("Status 202 Stacks 3 → 합 4", C2, f => f.Runtime.Statuses.First(s => s.InstanceId == 202).Stacks = 3, R(ValidationRule.StackLimit, St));
        Expect("Status 202 RemainingTicks 0", C2, f => f.Runtime.Statuses.First(s => s.InstanceId == 202).RemainingTicks = 0, R(V, St));
        Expect("Quest Progress 2 + Completed", C3, f => f.Runtime.Quests[0].State = QuestProgressState.Completed, R(ValidationRule.QuestStateMismatch, Qs));
        Expect("Quest Progress 4", C3, f => f.Runtime.Quests[0].Progress = 4, R(V, Qs));

        // 가변 속성
        Expect("Boolean IntValue 2", C3, f => f.Runtime.Attributes.First(a => a.AttributeId == 4).IntValue = 2, R(ValidationRule.AttributeValue, Attr));
        Expect("Real NaN", C3, f => f.Runtime.Attributes.First(a => a.AttributeId == 2).RealValue = double.NaN, R(ValidationRule.AttributeValue, Attr));
        Expect("Text null", C3, f => f.Runtime.Attributes.First(a => a.AttributeId == 3).TextValue = null, R(ValidationRule.AttributeValue, Attr));
        Expect("Integer 비활성 TextValue", C3, f => f.Runtime.Attributes.First(a => a.AttributeId == 1).TextValue = "x", R(ValidationRule.AttributeValue, Attr));
        Expect("LootTableId 999", C3, f => f.Runtime.Attributes.First(a => a.AttributeId == 5).IntValue = 999, R(ValidationRule.MissingReference, Attr));

        // WorldState
        Expect("CurrentTick -1", C1, f => f.Runtime.World.CurrentTick = -1, R(V, World));
        Expect("NextEntityId 2", C1, f => f.Runtime.World.NextEntityId = 2, R(ValidationRule.WorldCounter, World));
        Expect("NextInventoryInstanceId 103", C2, f => f.Runtime.World.NextInventoryInstanceId = 103, R(ValidationRule.WorldCounter, World));
        Expect("NextStatusInstanceId 202", C2, f => f.Runtime.World.NextStatusInstanceId = 202, R(ValidationRule.WorldCounter, World));

        // 삭제 이후 상태
        Expect("C3 Entity 1만 삭제 → 고아 참조", C3, f => f.Runtime.Entities.RemoveAll(e => e.EntityId == 1),
            R(ValidationRule.MissingReference, Tr), R(ValidationRule.MissingReference, Inv), R(ValidationRule.MissingReference, Eq),
            R(ValidationRule.MissingReference, St), R(ValidationRule.MissingReference, nameof(SkillState)), R(ValidationRule.MissingReference, Qs),
            R(ValidationRule.MissingReference, nameof(EntityRelation)), R(ValidationRule.MissingReference, nameof(PartyMember)),
            R(ValidationRule.MissingReference, Attr));
        // 양방향 관계의 양쪽 끝을 각각 보고하는지 확인
        {
            var f = NewFixture(C3);
            f.Runtime.Entities.RemoveAll(e => e.EntityId == 1);
            var rel = CanonicalStateValidator.Validate(f.Build())
                .Where(i => i.Rule == ValidationRule.MissingReference && i.Kind == nameof(EntityRelation)).ToList();
            Check("Entity 1 삭제 → 관계 Source·Target 양쪽 보고", rel.Count == 2, Issues(rel));
        }
        ExpectValid("C3 Entity 1과 참조 행 함께 삭제 → 유효", C3, f =>
        {
            var r = f.Runtime;
            r.Entities.RemoveAll(e => e.EntityId == 1);
            r.Transforms.RemoveAll(e => e.EntityId == 1);
            r.Inventory.RemoveAll(e => e.OwnerId == 1);
            r.Equipment.RemoveAll(e => e.EntityId == 1);
            r.Statuses.RemoveAll(e => e.EntityId == 1);
            r.Skills.RemoveAll(e => e.EntityId == 1);
            r.Quests.RemoveAll(e => e.EntityId == 1);
            r.Relations.RemoveAll(e => e.SourceId == 1 || e.TargetId == 1);
            r.PartyMembers.RemoveAll(e => e.EntityId == 1);
            r.Attributes.RemoveAll(e => e.EntityId == 1);
            // 키 카운터(3/104/203)는 원래 값 유지
        });
    }

    // ---------------- 격리 ----------------

    static void RunIsolation()
    {
        log.AppendLine("[Phase1] 변경 격리");
        var f = NewFixture(C2);
        var ds = f.Build();
        int before = ds.Master.ItemDefinitions.Count;
        f.Master.ItemDefinitions.Add(new ItemDefinition(504, "Extra", ItemType.Material, ItemRarity.Common, 1, 1, 0, 0));
        Check("Master 입력 목록 변경이 생성된 Master에 미반영", ds.Master.ItemDefinitions.Count == before && ds.Master.TotalCount == 15);
        Check("Master 목록은 수정 불가 컬렉션", ds.Master.ItemDefinitions is System.Collections.ObjectModel.ReadOnlyCollection<ItemDefinition>);

        var a = NewFixture(C2).Build();
        var b = NewFixture(C2).Build();
        a.Runtime.Entities[0].CurrentHp = 1;
        a.Runtime.Inventory.Clear();
        a.Runtime.World.CurrentTick = 999;
        Check("독립 fixture 간 Runtime 수정 격리",
            b.Runtime.Entities[0].CurrentHp == 75 && b.Runtime.Inventory.Count == 3 && b.Runtime.World.CurrentTick == 10);
    }
}
