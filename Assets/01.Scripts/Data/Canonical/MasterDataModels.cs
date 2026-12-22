using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    // Master와 Runtime이 공유하는 유일한 EntityType 선언
    public enum EntityType { Hero = 1, Monster = 2, Npc = 3, Boss = 4, Summon = 5 }
    public enum ItemType { Weapon = 1, Armor = 2, Consumable = 3, Material = 4 }
    public enum ItemRarity { Common = 1, Uncommon = 2, Rare = 3, Epic = 4, Legendary = 5 }
    public enum ZoneType { Town = 1, Field = 2 }
    public enum ItemTagId { Offensive = 1, Defensive = 2, Recovery = 3 }
    public enum StatusType { Poison = 1, Buff = 2 }
    public enum EffectType { AttackModifier = 1, DefenseModifier = 2, RestoreHp = 3 }
    public enum TargetType { Self = 1, SingleEntity = 2, Area = 3 }
    public enum QuestType { Hunt = 1, Collect = 2 }

    // ---- C1 ----

    public sealed class CharacterDefinition
    {
        public int DefinitionId { get; }
        public string Name { get; }
        public EntityType EntityType { get; }
        public int BaseHp { get; }
        public int BaseMp { get; }
        public int BaseAttack { get; }
        public int BaseDefense { get; }

        public CharacterDefinition(int definitionId, string name, EntityType entityType, int baseHp, int baseMp, int baseAttack, int baseDefense)
        {
            DefinitionId = definitionId; Name = name; EntityType = entityType;
            BaseHp = baseHp; BaseMp = baseMp; BaseAttack = baseAttack; BaseDefense = baseDefense;
        }
    }

    public sealed class ItemDefinition
    {
        public int ItemId { get; }
        public string Name { get; }
        public ItemType ItemType { get; }
        public ItemRarity Rarity { get; }
        public int Price { get; }
        public int RequiredLevel { get; }
        public int BaseAttack { get; }
        public int BaseDefense { get; }

        public ItemDefinition(int itemId, string name, ItemType itemType, ItemRarity rarity, int price, int requiredLevel, int baseAttack, int baseDefense)
        {
            ItemId = itemId; Name = name; ItemType = itemType; Rarity = rarity;
            Price = price; RequiredLevel = requiredLevel; BaseAttack = baseAttack; BaseDefense = baseDefense;
        }
    }

    public sealed class ZoneDefinition
    {
        public int ZoneId { get; }
        public string Name { get; }
        public ZoneType ZoneType { get; }
        public int RecommendedLevel { get; }

        public ZoneDefinition(int zoneId, string name, ZoneType zoneType, int recommendedLevel)
        {
            ZoneId = zoneId; Name = name; ZoneType = zoneType; RecommendedLevel = recommendedLevel;
        }
    }

    // ---- C2 ----

    public sealed class ItemTag
    {
        public int ItemId { get; }
        public ItemTagId TagId { get; }
        public ItemTag(int itemId, ItemTagId tagId) { ItemId = itemId; TagId = tagId; }
    }

    public sealed class StatusDefinition
    {
        public int StatusId { get; }
        public StatusType StatusType { get; }
        public int MaxStacks { get; }
        public int DefaultDuration { get; } // 틱

        public StatusDefinition(int statusId, StatusType statusType, int maxStacks, int defaultDuration)
        {
            StatusId = statusId; StatusType = statusType; MaxStacks = maxStacks; DefaultDuration = defaultDuration;
        }
    }

    public sealed class EffectDefinition
    {
        public int EffectId { get; }
        public EffectType EffectType { get; }
        public int Value { get; } // 부호 있는 효과 값

        public EffectDefinition(int effectId, EffectType effectType, int value)
        {
            EffectId = effectId; EffectType = effectType; Value = value;
        }
    }

    public sealed class ItemEffectLink
    {
        public int ItemId { get; }
        public int EffectId { get; }
        public ItemEffectLink(int itemId, int effectId) { ItemId = itemId; EffectId = effectId; }
    }

    // ---- C3 ----

    public sealed class SkillDefinition
    {
        public int SkillId { get; }
        public string Name { get; }
        public int MpCost { get; }
        public int Cooldown { get; } // 틱
        public TargetType TargetType { get; }

        public SkillDefinition(int skillId, string name, int mpCost, int cooldown, TargetType targetType)
        {
            SkillId = skillId; Name = name; MpCost = mpCost; Cooldown = cooldown; TargetType = targetType;
        }
    }

    public sealed class SkillEffectLink
    {
        public int SkillId { get; }
        public int EffectId { get; }
        public SkillEffectLink(int skillId, int effectId) { SkillId = skillId; EffectId = effectId; }
    }

    public sealed class QuestDefinition
    {
        public int QuestId { get; }
        public string Name { get; }
        public QuestType QuestType { get; }
        public int RequiredProgress { get; }

        public QuestDefinition(int questId, string name, QuestType questType, int requiredProgress)
        {
            QuestId = questId; Name = name; QuestType = questType; RequiredProgress = requiredProgress;
        }
    }

    public sealed class QuestReward
    {
        public int QuestId { get; }
        public int ItemId { get; }
        public int Quantity { get; }
        public QuestReward(int questId, int itemId, int quantity) { QuestId = questId; ItemId = itemId; Quantity = quantity; }
    }

    public sealed class LootTableEntry
    {
        public int LootTableId { get; } // 헤더 없는 그룹 ID
        public int ItemId { get; }
        public int Weight { get; }
        public LootTableEntry(int lootTableId, int itemId, int weight) { LootTableId = lootTableId; ItemId = itemId; Weight = weight; }
    }

    /// <summary>MasterData 생성용 가변 입력. 생성 후 수정해도 MasterData에는 반영되지 않는다.</summary>
    public sealed class MasterDataInput
    {
        public List<CharacterDefinition> CharacterDefinitions = new List<CharacterDefinition>();
        public List<ItemDefinition> ItemDefinitions = new List<ItemDefinition>();
        public List<ZoneDefinition> ZoneDefinitions = new List<ZoneDefinition>();
        public List<ItemTag> ItemTags = new List<ItemTag>();
        public List<StatusDefinition> StatusDefinitions = new List<StatusDefinition>();
        public List<EffectDefinition> EffectDefinitions = new List<EffectDefinition>();
        public List<ItemEffectLink> ItemEffectLinks = new List<ItemEffectLink>();
        public List<SkillDefinition> SkillDefinitions = new List<SkillDefinition>();
        public List<SkillEffectLink> SkillEffectLinks = new List<SkillEffectLink>();
        public List<QuestDefinition> QuestDefinitions = new List<QuestDefinition>();
        public List<QuestReward> QuestRewards = new List<QuestReward>();
        public List<LootTableEntry> LootTableEntries = new List<LootTableEntry>();
    }

    /// <summary>읽기 전용 Master 컨테이너. 입력 목록을 복사해 분리한다.</summary>
    public sealed class MasterData
    {
        public IReadOnlyList<CharacterDefinition> CharacterDefinitions { get; }
        public IReadOnlyList<ItemDefinition> ItemDefinitions { get; }
        public IReadOnlyList<ZoneDefinition> ZoneDefinitions { get; }
        public IReadOnlyList<ItemTag> ItemTags { get; }
        public IReadOnlyList<StatusDefinition> StatusDefinitions { get; }
        public IReadOnlyList<EffectDefinition> EffectDefinitions { get; }
        public IReadOnlyList<ItemEffectLink> ItemEffectLinks { get; }
        public IReadOnlyList<SkillDefinition> SkillDefinitions { get; }
        public IReadOnlyList<SkillEffectLink> SkillEffectLinks { get; }
        public IReadOnlyList<QuestDefinition> QuestDefinitions { get; }
        public IReadOnlyList<QuestReward> QuestRewards { get; }
        public IReadOnlyList<LootTableEntry> LootTableEntries { get; }

        public int TotalCount =>
            CharacterDefinitions.Count + ItemDefinitions.Count + ZoneDefinitions.Count +
            ItemTags.Count + StatusDefinitions.Count + EffectDefinitions.Count + ItemEffectLinks.Count +
            SkillDefinitions.Count + SkillEffectLinks.Count + QuestDefinitions.Count + QuestRewards.Count + LootTableEntries.Count;

        public MasterData(MasterDataInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            CharacterDefinitions = Copy(input.CharacterDefinitions, nameof(input.CharacterDefinitions));
            ItemDefinitions = Copy(input.ItemDefinitions, nameof(input.ItemDefinitions));
            ZoneDefinitions = Copy(input.ZoneDefinitions, nameof(input.ZoneDefinitions));
            ItemTags = Copy(input.ItemTags, nameof(input.ItemTags));
            StatusDefinitions = Copy(input.StatusDefinitions, nameof(input.StatusDefinitions));
            EffectDefinitions = Copy(input.EffectDefinitions, nameof(input.EffectDefinitions));
            ItemEffectLinks = Copy(input.ItemEffectLinks, nameof(input.ItemEffectLinks));
            SkillDefinitions = Copy(input.SkillDefinitions, nameof(input.SkillDefinitions));
            SkillEffectLinks = Copy(input.SkillEffectLinks, nameof(input.SkillEffectLinks));
            QuestDefinitions = Copy(input.QuestDefinitions, nameof(input.QuestDefinitions));
            QuestRewards = Copy(input.QuestRewards, nameof(input.QuestRewards));
            LootTableEntries = Copy(input.LootTableEntries, nameof(input.LootTableEntries));
        }

        static ReadOnlyCollection<T> Copy<T>(List<T> source, string name)
        {
            if (source == null) throw new ArgumentNullException(name);
            return Array.AsReadOnly(source.ToArray());
        }
    }
}
