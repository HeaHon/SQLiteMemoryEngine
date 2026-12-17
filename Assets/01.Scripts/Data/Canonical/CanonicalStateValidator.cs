using System;
using System.Collections.Generic;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    public enum ValidationRule
    {
        NullRecord,
        DuplicateKey,
        NonPositiveId,
        InvalidName,
        InvalidEnum,
        Complexity,
        MissingReference,
        ValueRange,         // 단일 필드 범위(수량, 내구도, 쿨다운 등)
        EntityTypeMismatch,
        HpRange,
        MpRange,
        AliveMismatch,
        NonFinite,
        TransformCardinality,
        EquipmentOwner,
        EquipmentSlotItem,
        DuplicateEquip,
        StackLimit,
        QuestStateMismatch,
        AttributeValue,
        WorldCounter,
    }

    public sealed class ValidationIssue
    {
        public ValidationRule Rule { get; }
        public string Kind { get; }   // 레코드 종류 (모델명)
        public string Key { get; }
        public string Message { get; }

        public ValidationIssue(ValidationRule rule, string kind, string key, string message)
        {
            Rule = rule; Kind = kind; Key = key; Message = message;
        }

        public override string ToString() => $"[{Rule}] {Kind}{Key}: {Message}";
    }

    /// <summary>
    /// Canonical 상태의 키·참조·타입·복잡도 불변 조건 검사. 입력을 변경하지 않는다.
    /// </summary>
    public static class CanonicalStateValidator
    {
        public static List<ValidationIssue> Validate(CanonicalDataSet data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var c = new Ctx(data);
            c.Run();
            return c.Issues;
        }

        sealed class Ctx
        {
            public readonly List<ValidationIssue> Issues = new List<ValidationIssue>();
            readonly CanonicalDataSet d;
            readonly MasterData m;
            readonly RuntimeData r;

            Dictionary<int, CharacterDefinition> chars;
            Dictionary<int, ItemDefinition> items;
            Dictionary<int, ZoneDefinition> zones;
            Dictionary<int, StatusDefinition> statusDefs;
            Dictionary<int, EffectDefinition> effects;
            Dictionary<int, SkillDefinition> skills;
            Dictionary<int, QuestDefinition> quests;
            HashSet<int> lootTables;
            Dictionary<int, EntityState> entities;
            Dictionary<int, TransformState> transforms;
            Dictionary<int, InventoryEntry> inventory;
            Dictionary<int, StatusInstance> statuses;

            public Ctx(CanonicalDataSet data) { d = data; m = data.Master; r = data.Runtime; }

            void Add(ValidationRule rule, string kind, object key, string msg) =>
                Issues.Add(new ValidationIssue(rule, kind, key == null ? "" : $"({key})", msg));

            public void Run()
            {
                if (!Enum.IsDefined(typeof(DataComplexity), d.Complexity))
                    Add(ValidationRule.InvalidEnum, nameof(CanonicalDataSet), null, $"Complexity {(int)d.Complexity}");

                // 1) 키 인덱스 (null·중복은 진단만 남기고 첫 행을 사용)
                chars = Index(m.CharacterDefinitions, nameof(CharacterDefinition), x => x.DefinitionId);
                items = Index(m.ItemDefinitions, nameof(ItemDefinition), x => x.ItemId);
                zones = Index(m.ZoneDefinitions, nameof(ZoneDefinition), x => x.ZoneId);
                Index(m.ItemTags, nameof(ItemTag), x => (x.ItemId, x.TagId));
                statusDefs = Index(m.StatusDefinitions, nameof(StatusDefinition), x => x.StatusId);
                effects = Index(m.EffectDefinitions, nameof(EffectDefinition), x => x.EffectId);
                Index(m.ItemEffectLinks, nameof(ItemEffectLink), x => (x.ItemId, x.EffectId));
                skills = Index(m.SkillDefinitions, nameof(SkillDefinition), x => x.SkillId);
                Index(m.SkillEffectLinks, nameof(SkillEffectLink), x => (x.SkillId, x.EffectId));
                quests = Index(m.QuestDefinitions, nameof(QuestDefinition), x => x.QuestId);
                Index(m.QuestRewards, nameof(QuestReward), x => (x.QuestId, x.ItemId));
                Index(m.LootTableEntries, nameof(LootTableEntry), x => (x.LootTableId, x.ItemId));
                lootTables = new HashSet<int>();
                foreach (var x in m.LootTableEntries) if (x != null) lootTables.Add(x.LootTableId);

                entities = Index(r.Entities, nameof(EntityState), x => x.EntityId);
                transforms = Index(r.Transforms, nameof(TransformState), x => x.EntityId);
                inventory = Index(r.Inventory, nameof(InventoryEntry), x => x.InstanceId);
                Index(r.Equipment, nameof(EquipmentState), x => (x.EntityId, x.SlotType));
                statuses = Index(r.Statuses, nameof(StatusInstance), x => x.InstanceId);
                Index(r.Skills, nameof(SkillState), x => (x.EntityId, x.SkillId));
                Index(r.Quests, nameof(QuestState), x => (x.EntityId, x.QuestId));
                Index(r.Relations, nameof(EntityRelation), x => (x.SourceId, x.TargetId, x.RelationType));
                Index(r.PartyMembers, nameof(PartyMember), x => (x.PartyId, x.EntityId));
                Index(r.Attributes, nameof(EntityAttribute), x => (x.EntityId, x.AttributeId));

                // 2) 복잡도 단계
                Tier(m.ItemTags.Count, nameof(ItemTag), DataComplexity.C2_Mid);
                Tier(m.StatusDefinitions.Count, nameof(StatusDefinition), DataComplexity.C2_Mid);
                Tier(m.EffectDefinitions.Count, nameof(EffectDefinition), DataComplexity.C2_Mid);
                Tier(m.ItemEffectLinks.Count, nameof(ItemEffectLink), DataComplexity.C2_Mid);
                Tier(r.Inventory.Count, nameof(InventoryEntry), DataComplexity.C2_Mid);
                Tier(r.Equipment.Count, nameof(EquipmentState), DataComplexity.C2_Mid);
                Tier(r.Statuses.Count, nameof(StatusInstance), DataComplexity.C2_Mid);
                Tier(m.SkillDefinitions.Count, nameof(SkillDefinition), DataComplexity.C3_High);
                Tier(m.SkillEffectLinks.Count, nameof(SkillEffectLink), DataComplexity.C3_High);
                Tier(m.QuestDefinitions.Count, nameof(QuestDefinition), DataComplexity.C3_High);
                Tier(m.QuestRewards.Count, nameof(QuestReward), DataComplexity.C3_High);
                Tier(m.LootTableEntries.Count, nameof(LootTableEntry), DataComplexity.C3_High);
                Tier(r.Skills.Count, nameof(SkillState), DataComplexity.C3_High);
                Tier(r.Quests.Count, nameof(QuestState), DataComplexity.C3_High);
                Tier(r.Relations.Count, nameof(EntityRelation), DataComplexity.C3_High);
                Tier(r.PartyMembers.Count, nameof(PartyMember), DataComplexity.C3_High);
                Tier(r.Attributes.Count, nameof(EntityAttribute), DataComplexity.C3_High);

                // 3) 레코드별 FK·범위·교차 조건
                CheckMaster();
                CheckRuntimeC1();
                CheckRuntimeC2();
                CheckRuntimeC3();
                CheckWorld();
            }

            Dictionary<TKey, T> Index<T, TKey>(IEnumerable<T> rows, string kind, Func<T, TKey> key) where T : class
            {
                var map = new Dictionary<TKey, T>();
                int i = 0;
                foreach (var row in rows)
                {
                    if (row == null) Add(ValidationRule.NullRecord, kind, $"index {i}", "null 항목");
                    else
                    {
                        var k = key(row);
                        if (map.ContainsKey(k)) Add(ValidationRule.DuplicateKey, kind, k, "중복 키");
                        else map.Add(k, row);
                    }
                    i++;
                }
                return map;
            }

            void Tier(int count, string kind, DataComplexity introduced)
            {
                if (count > 0 && d.Complexity < introduced)
                    Add(ValidationRule.Complexity, kind, null, $"{introduced} 모델이 {d.Complexity}에 {count}건 존재");
            }

            void Id(int id, string kind, object key, string field)
            {
                if (id <= 0) Add(ValidationRule.NonPositiveId, kind, key, $"{field}={id}");
            }

            void Name(string name, string kind, object key)
            {
                if (string.IsNullOrWhiteSpace(name)) Add(ValidationRule.InvalidName, kind, key, "이름이 비었거나 공백");
            }

            void Defined<TEnum>(TEnum value, string kind, object key) where TEnum : struct
            {
                if (!Enum.IsDefined(typeof(TEnum), value))
                    Add(ValidationRule.InvalidEnum, kind, key, $"{typeof(TEnum).Name}={Convert.ToInt32(value)}");
            }

            void Ref<T>(Dictionary<int, T> target, int id, string kind, object key, string field)
            {
                if (!target.ContainsKey(id)) Add(ValidationRule.MissingReference, kind, key, $"{field}={id} 대상 없음");
            }

            void Range(bool ok, string kind, object key, string msg)
            {
                if (!ok) Add(ValidationRule.ValueRange, kind, key, msg);
            }

            void CheckMaster()
            {
                foreach (var x in m.CharacterDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(CharacterDefinition);
                    Id(x.DefinitionId, k, x.DefinitionId, "DefinitionId");
                    Name(x.Name, k, x.DefinitionId);
                    Defined(x.EntityType, k, x.DefinitionId);
                    Range(x.BaseHp > 0 && x.BaseMp >= 0 && x.BaseAttack >= 0 && x.BaseDefense >= 0, k, x.DefinitionId, "기본 스탯 범위");
                }
                foreach (var x in m.ItemDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(ItemDefinition);
                    Id(x.ItemId, k, x.ItemId, "ItemId");
                    Name(x.Name, k, x.ItemId);
                    Defined(x.ItemType, k, x.ItemId);
                    Defined(x.Rarity, k, x.ItemId);
                    Range(x.Price >= 0 && x.RequiredLevel >= 1 && x.BaseAttack >= 0 && x.BaseDefense >= 0, k, x.ItemId, "가격·레벨·스탯 범위");
                }
                foreach (var x in m.ZoneDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(ZoneDefinition);
                    Id(x.ZoneId, k, x.ZoneId, "ZoneId");
                    Name(x.Name, k, x.ZoneId);
                    Defined(x.ZoneType, k, x.ZoneId);
                    Range(x.RecommendedLevel >= 1, k, x.ZoneId, "RecommendedLevel < 1");
                }
                foreach (var x in m.ItemTags)
                {
                    if (x == null) continue;
                    const string k = nameof(ItemTag);
                    var key = (x.ItemId, x.TagId);
                    Ref(items, x.ItemId, k, key, "ItemId");
                    Defined(x.TagId, k, key);
                }
                foreach (var x in m.StatusDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(StatusDefinition);
                    Id(x.StatusId, k, x.StatusId, "StatusId");
                    Defined(x.StatusType, k, x.StatusId);
                    Range(x.MaxStacks > 0 && x.DefaultDuration > 0, k, x.StatusId, "MaxStacks/DefaultDuration ≤ 0");
                }
                foreach (var x in m.EffectDefinitions)
                {
                    if (x == null) continue;
                    Id(x.EffectId, nameof(EffectDefinition), x.EffectId, "EffectId");
                    Defined(x.EffectType, nameof(EffectDefinition), x.EffectId);
                }
                foreach (var x in m.ItemEffectLinks)
                {
                    if (x == null) continue;
                    var key = (x.ItemId, x.EffectId);
                    Ref(items, x.ItemId, nameof(ItemEffectLink), key, "ItemId");
                    Ref(effects, x.EffectId, nameof(ItemEffectLink), key, "EffectId");
                }
                foreach (var x in m.SkillDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(SkillDefinition);
                    Id(x.SkillId, k, x.SkillId, "SkillId");
                    Name(x.Name, k, x.SkillId);
                    Defined(x.TargetType, k, x.SkillId);
                    Range(x.MpCost >= 0 && x.Cooldown >= 0, k, x.SkillId, "MpCost/Cooldown < 0");
                }
                foreach (var x in m.SkillEffectLinks)
                {
                    if (x == null) continue;
                    var key = (x.SkillId, x.EffectId);
                    Ref(skills, x.SkillId, nameof(SkillEffectLink), key, "SkillId");
                    Ref(effects, x.EffectId, nameof(SkillEffectLink), key, "EffectId");
                }
                foreach (var x in m.QuestDefinitions)
                {
                    if (x == null) continue;
                    const string k = nameof(QuestDefinition);
                    Id(x.QuestId, k, x.QuestId, "QuestId");
                    Name(x.Name, k, x.QuestId);
                    Defined(x.QuestType, k, x.QuestId);
                    Range(x.RequiredProgress > 0, k, x.QuestId, "RequiredProgress ≤ 0");
                }
                foreach (var x in m.QuestRewards)
                {
                    if (x == null) continue;
                    const string k = nameof(QuestReward);
                    var key = (x.QuestId, x.ItemId);
                    Ref(quests, x.QuestId, k, key, "QuestId");
                    Ref(items, x.ItemId, k, key, "ItemId");
                    Range(x.Quantity > 0, k, key, "Quantity ≤ 0");
                }
                foreach (var x in m.LootTableEntries)
                {
                    if (x == null) continue;
                    const string k = nameof(LootTableEntry);
                    var key = (x.LootTableId, x.ItemId);
                    Id(x.LootTableId, k, key, "LootTableId");
                    Ref(items, x.ItemId, k, key, "ItemId");
                    Range(x.Weight > 0, k, key, "Weight ≤ 0");
                }
            }

            void CheckRuntimeC1()
            {
                foreach (var e in r.Entities)
                {
                    if (e == null) continue;
                    const string k = nameof(EntityState);
                    var key = e.EntityId;
                    Id(e.EntityId, k, key, "EntityId");
                    Defined(e.EntityType, k, key);
                    if (!chars.TryGetValue(e.DefinitionId, out var def))
                        Add(ValidationRule.MissingReference, k, key, $"DefinitionId={e.DefinitionId} 대상 없음");
                    else if (def.EntityType != e.EntityType)
                        Add(ValidationRule.EntityTypeMismatch, k, key, $"{e.EntityType} ≠ 정의 {def.EntityType}");
                    Range(e.Level >= 1 && e.MaxHp > 0 && e.MaxMp >= 0 && e.Attack >= 0 && e.Defense >= 0, k, key, "Level/Max/공방 범위");
                    if (e.CurrentHp < 0 || e.CurrentHp > e.MaxHp)
                        Add(ValidationRule.HpRange, k, key, $"HP {e.CurrentHp}/{e.MaxHp}");
                    if (e.CurrentMp < 0 || e.CurrentMp > e.MaxMp)
                        Add(ValidationRule.MpRange, k, key, $"MP {e.CurrentMp}/{e.MaxMp}");
                    if (e.IsAlive != (e.CurrentHp > 0))
                        Add(ValidationRule.AliveMismatch, k, key, $"IsAlive={e.IsAlive}, HP={e.CurrentHp}");
                    if (!transforms.ContainsKey(e.EntityId))
                        Add(ValidationRule.TransformCardinality, nameof(TransformState), key, "엔티티의 Transform 없음");
                }
                foreach (var t in r.Transforms)
                {
                    if (t == null) continue;
                    const string k = nameof(TransformState);
                    Ref(entities, t.EntityId, k, t.EntityId, "EntityId");
                    Ref(zones, t.ZoneId, k, t.EntityId, "ZoneId");
                    if (!float.IsFinite(t.PosX) || !float.IsFinite(t.PosY) || !float.IsFinite(t.PosZ))
                        Add(ValidationRule.NonFinite, k, t.EntityId, $"Pos=({t.PosX}, {t.PosY}, {t.PosZ})");
                }
            }

            void CheckRuntimeC2()
            {
                foreach (var x in r.Inventory)
                {
                    if (x == null) continue;
                    const string k = nameof(InventoryEntry);
                    Id(x.InstanceId, k, x.InstanceId, "InstanceId");
                    Ref(entities, x.OwnerId, k, x.InstanceId, "OwnerId");
                    Ref(items, x.ItemId, k, x.InstanceId, "ItemId");
                    Range(x.Quantity > 0, k, x.InstanceId, $"Quantity={x.Quantity}");
                    Range(x.Durability >= 0 && x.Durability <= 100, k, x.InstanceId, $"Durability={x.Durability}");
                }

                var equippedBy = new Dictionary<int, EquipmentState>();
                foreach (var x in r.Equipment)
                {
                    if (x == null) continue;
                    const string k = nameof(EquipmentState);
                    var key = (x.EntityId, x.SlotType);
                    Ref(entities, x.EntityId, k, key, "EntityId");
                    Defined(x.SlotType, k, key);
                    if (equippedBy.TryGetValue(x.InstanceId, out var prev))
                        Add(ValidationRule.DuplicateEquip, k, key, $"InstanceId={x.InstanceId}가 {prev.SlotType}에도 장착");
                    else equippedBy.Add(x.InstanceId, x);

                    if (!inventory.TryGetValue(x.InstanceId, out var inv))
                    {
                        Add(ValidationRule.MissingReference, k, key, $"InstanceId={x.InstanceId} 대상 없음");
                        continue;
                    }
                    if (inv.OwnerId != x.EntityId)
                        Add(ValidationRule.EquipmentOwner, k, key, $"소유자 {inv.OwnerId} ≠ 장착자 {x.EntityId}");
                    if (items.TryGetValue(inv.ItemId, out var item))
                    {
                        bool ok = (x.SlotType == SlotType.MainHand && item.ItemType == ItemType.Weapon)
                               || (x.SlotType == SlotType.Body && item.ItemType == ItemType.Armor);
                        if (!ok) Add(ValidationRule.EquipmentSlotItem, k, key, $"{item.ItemType}은 {x.SlotType} 불가");
                    }
                }

                var stackSums = new Dictionary<(int, int), long>();
                foreach (var x in r.Statuses)
                {
                    if (x == null) continue;
                    const string k = nameof(StatusInstance);
                    Id(x.InstanceId, k, x.InstanceId, "InstanceId");
                    Ref(entities, x.EntityId, k, x.InstanceId, "EntityId");
                    Ref(statusDefs, x.StatusId, k, x.InstanceId, "StatusId");
                    Range(x.Stacks > 0, k, x.InstanceId, $"Stacks={x.Stacks}");
                    Range(x.RemainingTicks > 0, k, x.InstanceId, $"RemainingTicks={x.RemainingTicks}");
                    var g = (x.EntityId, x.StatusId);
                    stackSums.TryGetValue(g, out var sum);
                    stackSums[g] = sum + x.Stacks;
                }
                foreach (var kv in stackSums)
                    if (statusDefs.TryGetValue(kv.Key.Item2, out var def) && kv.Value > def.MaxStacks)
                        Add(ValidationRule.StackLimit, nameof(StatusInstance), kv.Key, $"Stacks 합 {kv.Value} > {def.MaxStacks}");
            }

            void CheckRuntimeC3()
            {
                foreach (var x in r.Skills)
                {
                    if (x == null) continue;
                    const string k = nameof(SkillState);
                    var key = (x.EntityId, x.SkillId);
                    Ref(entities, x.EntityId, k, key, "EntityId");
                    Ref(skills, x.SkillId, k, key, "SkillId");
                    Range(x.RemainingCooldown >= 0, k, key, $"RemainingCooldown={x.RemainingCooldown}");
                }
                foreach (var x in r.Quests)
                {
                    if (x == null) continue;
                    const string k = nameof(QuestState);
                    var key = (x.EntityId, x.QuestId);
                    Ref(entities, x.EntityId, k, key, "EntityId");
                    Defined(x.State, k, key);
                    if (!quests.TryGetValue(x.QuestId, out var q))
                    {
                        Add(ValidationRule.MissingReference, k, key, $"QuestId={x.QuestId} 대상 없음");
                        continue;
                    }
                    if (x.Progress < 0 || x.Progress > q.RequiredProgress)
                        Add(ValidationRule.ValueRange, k, key, $"Progress {x.Progress}/{q.RequiredProgress}");
                    else if ((x.State == QuestProgressState.InProgress) != (x.Progress < q.RequiredProgress))
                        Add(ValidationRule.QuestStateMismatch, k, key, $"{x.State} with Progress {x.Progress}/{q.RequiredProgress}");
                }
                foreach (var x in r.Relations)
                {
                    if (x == null) continue;
                    const string k = nameof(EntityRelation);
                    var key = (x.SourceId, x.TargetId, x.RelationType);
                    Ref(entities, x.SourceId, k, key, "SourceId");
                    Ref(entities, x.TargetId, k, key, "TargetId");
                    Defined(x.RelationType, k, key);
                    Range(x.SourceId != x.TargetId, k, key, "자기 자신 참조");
                }
                foreach (var x in r.PartyMembers)
                {
                    if (x == null) continue;
                    const string k = nameof(PartyMember);
                    var key = (x.PartyId, x.EntityId);
                    Id(x.PartyId, k, key, "PartyId");
                    Ref(entities, x.EntityId, k, key, "EntityId");
                    Defined(x.Role, k, key);
                }
                foreach (var x in r.Attributes)
                {
                    if (x == null) continue;
                    const string k = nameof(EntityAttribute);
                    var key = (x.EntityId, x.AttributeId);
                    Ref(entities, x.EntityId, k, key, "EntityId");
                    Id(x.AttributeId, k, key, "AttributeId");
                    Defined(x.ValueType, k, key);
                    CheckAttributeValue(x, k, key);
                }
            }

            void CheckAttributeValue(EntityAttribute x, string k, object key)
            {
                bool ok;
                switch (x.ValueType)
                {
                    case AttributeValueType.Integer: ok = x.RealValue == 0 && x.TextValue == null; break;
                    case AttributeValueType.Boolean: ok = (x.IntValue == 0 || x.IntValue == 1) && x.RealValue == 0 && x.TextValue == null; break;
                    case AttributeValueType.Real: ok = x.IntValue == 0 && double.IsFinite(x.RealValue) && x.TextValue == null; break;
                    case AttributeValueType.Text: ok = x.IntValue == 0 && x.RealValue == 0 && x.TextValue != null; break;
                    default: return; // InvalidEnum으로 이미 보고
                }
                if (!ok) Add(ValidationRule.AttributeValue, k, key, $"{x.ValueType} 표현 위반 (Int={x.IntValue}, Real={x.RealValue}, Text={(x.TextValue == null ? "null" : "\"" + x.TextValue + "\"")})");

                if (x.AttributeId != EntityAttribute.LootTableAttributeId) return;
                if (x.ValueType != AttributeValueType.Integer || x.IntValue <= 0 || x.IntValue > int.MaxValue)
                    Add(ValidationRule.AttributeValue, k, key, "LootTableId는 양수 int Integer여야 함");
                else if (!lootTables.Contains((int)x.IntValue))
                    Add(ValidationRule.MissingReference, k, key, $"LootTableId={x.IntValue} 그룹 없음");
            }

            void CheckWorld()
            {
                var w = r.World;
                const string k = nameof(WorldState);
                Range(w.CurrentTick >= 0 && w.CurrentTurn >= 0, k, null, $"Tick={w.CurrentTick}, Turn={w.CurrentTurn}");
                Counter(w.NextEntityId, entities.Keys, "NextEntityId");
                Counter(w.NextInventoryInstanceId, inventory.Keys, "NextInventoryInstanceId");
                Counter(w.NextStatusInstanceId, statuses.Keys, "NextStatusInstanceId");
            }

            void Counter(int next, IEnumerable<int> existing, string field)
            {
                int max = 0;
                foreach (var id in existing) if (id > max) max = id;
                if (next <= max || next <= 0)
                    Add(ValidationRule.WorldCounter, nameof(WorldState), null, $"{field}={next}, 현존 최댓값={max}");
            }
        }
    }
}
