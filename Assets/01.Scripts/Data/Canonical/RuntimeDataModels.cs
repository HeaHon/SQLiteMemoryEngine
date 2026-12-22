using System;
using System.Collections.Generic;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    public enum SlotType { MainHand = 1, Body = 2 }
    public enum QuestProgressState { InProgress = 1, Completed = 2, Rewarded = 3 }
    public enum RelationType { Ally = 1, Enemy = 2 }
    public enum PartyRole { Leader = 1, Member = 2 }
    public enum AttributeValueType { Integer = 0, Real = 1, Text = 2, Boolean = 3 }

    // Runtime 레코드: 키 필드는 readonly, 나머지는 세션이 갱신할 수 있다.

    // ---- C1 ----

    public sealed class EntityState
    {
        public readonly int EntityId;
        public int DefinitionId;
        public EntityType EntityType;
        public int Level;
        public int CurrentHp;
        public int MaxHp;
        public int CurrentMp;
        public int MaxMp;
        public int Attack;
        public int Defense;
        public bool IsAlive;

        public EntityState(int entityId, int definitionId, EntityType entityType, int level,
            int currentHp, int maxHp, int currentMp, int maxMp, int attack, int defense, bool isAlive)
        {
            EntityId = entityId; DefinitionId = definitionId; EntityType = entityType; Level = level;
            CurrentHp = currentHp; MaxHp = maxHp; CurrentMp = currentMp; MaxMp = maxMp;
            Attack = attack; Defense = defense; IsAlive = isAlive;
        }
    }

    public sealed class TransformState
    {
        public readonly int EntityId;
        public int ZoneId;
        public float PosX;
        public float PosY;
        public float PosZ;

        public TransformState(int entityId, int zoneId, float posX, float posY, float posZ)
        {
            EntityId = entityId; ZoneId = zoneId; PosX = posX; PosY = posY; PosZ = posZ;
        }
    }

    public sealed class WorldState
    {
        public long CurrentTick;
        public int CurrentTurn;
        public ulong RandomState; // 64비트 원본 값
        public int NextEntityId;
        public int NextInventoryInstanceId;
        public int NextStatusInstanceId;

        public WorldState(long currentTick, int currentTurn, ulong randomState,
            int nextEntityId, int nextInventoryInstanceId, int nextStatusInstanceId)
        {
            CurrentTick = currentTick; CurrentTurn = currentTurn; RandomState = randomState;
            NextEntityId = nextEntityId; NextInventoryInstanceId = nextInventoryInstanceId; NextStatusInstanceId = nextStatusInstanceId;
        }
    }

    // ---- C2 ----

    public sealed class InventoryEntry
    {
        public readonly int InstanceId;
        public int OwnerId;
        public int ItemId;
        public int Quantity;
        public int Durability;

        public InventoryEntry(int instanceId, int ownerId, int itemId, int quantity, int durability)
        {
            InstanceId = instanceId; OwnerId = ownerId; ItemId = itemId; Quantity = quantity; Durability = durability;
        }
    }

    public sealed class EquipmentState
    {
        public readonly int EntityId;
        public readonly SlotType SlotType;
        public int InstanceId;

        public EquipmentState(int entityId, SlotType slotType, int instanceId)
        {
            EntityId = entityId; SlotType = slotType; InstanceId = instanceId;
        }
    }

    public sealed class StatusInstance
    {
        public readonly int InstanceId;
        public int EntityId;
        public int StatusId;
        public int Stacks;
        public int RemainingTicks;

        public StatusInstance(int instanceId, int entityId, int statusId, int stacks, int remainingTicks)
        {
            InstanceId = instanceId; EntityId = entityId; StatusId = statusId; Stacks = stacks; RemainingTicks = remainingTicks;
        }
    }

    // ---- C3 ----

    public sealed class SkillState
    {
        public readonly int EntityId;
        public readonly int SkillId;
        public int RemainingCooldown;

        public SkillState(int entityId, int skillId, int remainingCooldown)
        {
            EntityId = entityId; SkillId = skillId; RemainingCooldown = remainingCooldown;
        }
    }

    public sealed class QuestState
    {
        public readonly int EntityId;
        public readonly int QuestId;
        public int Progress;
        public QuestProgressState State;

        public QuestState(int entityId, int questId, int progress, QuestProgressState state)
        {
            EntityId = entityId; QuestId = questId; Progress = progress; State = state;
        }
    }

    public sealed class EntityRelation
    {
        public readonly int SourceId;
        public readonly int TargetId;
        public readonly RelationType RelationType;

        public EntityRelation(int sourceId, int targetId, RelationType relationType)
        {
            SourceId = sourceId; TargetId = targetId; RelationType = relationType;
        }
    }

    public sealed class PartyMember
    {
        public readonly int PartyId;
        public readonly int EntityId;
        public PartyRole Role;

        public PartyMember(int partyId, int entityId, PartyRole role)
        {
            PartyId = partyId; EntityId = entityId; Role = role;
        }
    }

    /// <summary>Typed Attribute. 활성 슬롯 하나만 값을 갖고 비활성 숫자 슬롯은 0, 텍스트 슬롯은 null이다.</summary>
    public sealed class EntityAttribute
    {
        public const int LootTableAttributeId = 5; // Integer 전용, LootTableEntry 그룹 참조

        public readonly int EntityId;
        public readonly int AttributeId;
        public AttributeValueType ValueType;
        public long IntValue;
        public double RealValue;
        public string TextValue;

        public EntityAttribute(int entityId, int attributeId, AttributeValueType valueType, long intValue, double realValue, string textValue)
        {
            EntityId = entityId; AttributeId = attributeId; ValueType = valueType;
            IntValue = intValue; RealValue = realValue; TextValue = textValue;
        }
    }

    /// <summary>갱신 가능한 Runtime 컨테이너. 항상 하나의 WorldState를 가진다.</summary>
    public sealed class RuntimeData
    {
        public readonly WorldState World;

        public readonly List<EntityState> Entities = new List<EntityState>();
        public readonly List<TransformState> Transforms = new List<TransformState>();
        public readonly List<InventoryEntry> Inventory = new List<InventoryEntry>();
        public readonly List<EquipmentState> Equipment = new List<EquipmentState>();
        public readonly List<StatusInstance> Statuses = new List<StatusInstance>();
        public readonly List<SkillState> Skills = new List<SkillState>();
        public readonly List<QuestState> Quests = new List<QuestState>();
        public readonly List<EntityRelation> Relations = new List<EntityRelation>();
        public readonly List<PartyMember> PartyMembers = new List<PartyMember>();
        public readonly List<EntityAttribute> Attributes = new List<EntityAttribute>();

        // WorldState 1건 포함
        public int TotalCount =>
            1 + Entities.Count + Transforms.Count + Inventory.Count + Equipment.Count + Statuses.Count +
            Skills.Count + Quests.Count + Relations.Count + PartyMembers.Count + Attributes.Count;

        public RuntimeData(WorldState world)
        {
            World = world ?? throw new ArgumentNullException(nameof(world));
        }
    }
}
