using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    /// <summary>
    /// §5.2 정규화 바이트를 SHA-256에 순차 전달하는 작성기.
    /// 정수는 little-endian 고정 폭, bool은 1바이트, 문자열은 int32 UTF-8 바이트 길이(null=-1) + 본문.
    /// </summary>
    public sealed class CanonicalHashWriter : IDisposable
    {
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        readonly byte[] buffer = new byte[64 * 1024];
        int length;

        public void WriteInt32(int v) { Reserve(4); BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(length), v); length += 4; }
        public void WriteInt64(long v) { Reserve(8); BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(length), v); length += 8; }
        public void WriteUInt64(ulong v) { Reserve(8); BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(length), v); length += 8; }
        public void WriteBool(bool v) { Reserve(1); buffer[length++] = v ? (byte)1 : (byte)0; }

        // -0은 +0과 같은 상태로 기록한다.
        public void WriteSingle(float v) => WriteInt32(BitConverter.SingleToInt32Bits(v == 0f ? 0f : v));
        public void WriteDouble(double v) => WriteInt64(BitConverter.DoubleToInt64Bits(v == 0d ? 0d : v));

        public void WriteString(string s)
        {
            if (s == null) { WriteInt32(-1); return; }
            var bytes = StrictUtf8.GetBytes(s);
            WriteInt32(bytes.Length);
            Flush();
            hash.AppendData(bytes);
        }

        void Reserve(int n) { if (length + n > buffer.Length) Flush(); }

        void Flush()
        {
            if (length == 0) return;
            hash.AppendData(buffer, 0, length);
            length = 0;
        }

        /// <summary>소문자 64자리 hex SHA-256.</summary>
        public string FinishHex()
        {
            Flush();
            var digest = hash.GetHashAndReset();
            var sb = new StringBuilder(digest.Length * 2);
            foreach (var b in digest) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public void Dispose() => hash.Dispose();
    }

    /// <summary>
    /// 저장 형태와 무관한 Canonical 논리 상태 해시 (형식 버전 1).
    /// 순서: 도메인 태그, 형식 버전, 스키마 버전, Complexity, Master 섹션, Runtime 섹션.
    /// 각 모델: 모델 태그, 행 수, 키 오름차순 행(선언된 필드 순서). 목록 순서와 무관하다.
    /// </summary>
    public static class CanonicalStateHash
    {
        public const string DomainTag = "SQLiteMemoryEngine.CanonicalState.V1";
        public const int FormatVersion = 1;

        const int MasterSectionTag = 1, RuntimeSectionTag = 2;

        // 모델 태그: 명세 §6.1(Master)과 §7.1(Runtime)의 표 순서
        public const int TagCharacterDefinition = 1, TagItemDefinition = 2, TagZoneDefinition = 3, TagItemTag = 4,
            TagStatusDefinition = 5, TagEffectDefinition = 6, TagItemEffectLink = 7, TagSkillDefinition = 8,
            TagSkillEffectLink = 9, TagQuestDefinition = 10, TagQuestReward = 11, TagLootTableEntry = 12;
        public const int TagEntityState = 101, TagTransformState = 102, TagWorldState = 103, TagInventoryEntry = 104,
            TagEquipmentState = 105, TagStatusInstance = 106, TagSkillState = 107, TagQuestState = 108,
            TagEntityRelation = 109, TagPartyMember = 110, TagEntityAttribute = 111;

        /// <summary>
        /// null 행이나 중복 키가 있으면 InvalidOperationException. 값 범위 검증은 CanonicalStateValidator의 몫이다.
        /// </summary>
        public static string Compute(CanonicalDataSet data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var m = data.Master;
            var r = data.Runtime;

            using (var w = new CanonicalHashWriter())
            {
                w.WriteString(DomainTag);
                w.WriteInt32(FormatVersion);
                w.WriteInt32(CanonicalDataSet.SchemaVersion);
                w.WriteInt32((int)data.Complexity);

                w.WriteInt32(MasterSectionTag);
                Model(w, TagCharacterDefinition, nameof(CharacterDefinition), m.CharacterDefinitions,
                    (a, b) => a.DefinitionId.CompareTo(b.DefinitionId),
                    x => { w.WriteInt32(x.DefinitionId); w.WriteString(x.Name); w.WriteInt32((int)x.EntityType); w.WriteInt32(x.BaseHp); w.WriteInt32(x.BaseMp); w.WriteInt32(x.BaseAttack); w.WriteInt32(x.BaseDefense); });
                Model(w, TagItemDefinition, nameof(ItemDefinition), m.ItemDefinitions,
                    (a, b) => a.ItemId.CompareTo(b.ItemId),
                    x => { w.WriteInt32(x.ItemId); w.WriteString(x.Name); w.WriteInt32((int)x.ItemType); w.WriteInt32((int)x.Rarity); w.WriteInt32(x.Price); w.WriteInt32(x.RequiredLevel); w.WriteInt32(x.BaseAttack); w.WriteInt32(x.BaseDefense); });
                Model(w, TagZoneDefinition, nameof(ZoneDefinition), m.ZoneDefinitions,
                    (a, b) => a.ZoneId.CompareTo(b.ZoneId),
                    x => { w.WriteInt32(x.ZoneId); w.WriteString(x.Name); w.WriteInt32((int)x.ZoneType); w.WriteInt32(x.RecommendedLevel); });
                Model(w, TagItemTag, nameof(ItemTag), m.ItemTags,
                    (a, b) => Cmp(a.ItemId, b.ItemId, (int)a.TagId, (int)b.TagId),
                    x => { w.WriteInt32(x.ItemId); w.WriteInt32((int)x.TagId); });
                Model(w, TagStatusDefinition, nameof(StatusDefinition), m.StatusDefinitions,
                    (a, b) => a.StatusId.CompareTo(b.StatusId),
                    x => { w.WriteInt32(x.StatusId); w.WriteInt32((int)x.StatusType); w.WriteInt32(x.MaxStacks); w.WriteInt32(x.DefaultDuration); });
                Model(w, TagEffectDefinition, nameof(EffectDefinition), m.EffectDefinitions,
                    (a, b) => a.EffectId.CompareTo(b.EffectId),
                    x => { w.WriteInt32(x.EffectId); w.WriteInt32((int)x.EffectType); w.WriteInt32(x.Value); });
                Model(w, TagItemEffectLink, nameof(ItemEffectLink), m.ItemEffectLinks,
                    (a, b) => Cmp(a.ItemId, b.ItemId, a.EffectId, b.EffectId),
                    x => { w.WriteInt32(x.ItemId); w.WriteInt32(x.EffectId); });
                Model(w, TagSkillDefinition, nameof(SkillDefinition), m.SkillDefinitions,
                    (a, b) => a.SkillId.CompareTo(b.SkillId),
                    x => { w.WriteInt32(x.SkillId); w.WriteString(x.Name); w.WriteInt32(x.MpCost); w.WriteInt32(x.Cooldown); w.WriteInt32((int)x.TargetType); });
                Model(w, TagSkillEffectLink, nameof(SkillEffectLink), m.SkillEffectLinks,
                    (a, b) => Cmp(a.SkillId, b.SkillId, a.EffectId, b.EffectId),
                    x => { w.WriteInt32(x.SkillId); w.WriteInt32(x.EffectId); });
                Model(w, TagQuestDefinition, nameof(QuestDefinition), m.QuestDefinitions,
                    (a, b) => a.QuestId.CompareTo(b.QuestId),
                    x => { w.WriteInt32(x.QuestId); w.WriteString(x.Name); w.WriteInt32((int)x.QuestType); w.WriteInt32(x.RequiredProgress); });
                Model(w, TagQuestReward, nameof(QuestReward), m.QuestRewards,
                    (a, b) => Cmp(a.QuestId, b.QuestId, a.ItemId, b.ItemId),
                    x => { w.WriteInt32(x.QuestId); w.WriteInt32(x.ItemId); w.WriteInt32(x.Quantity); });
                Model(w, TagLootTableEntry, nameof(LootTableEntry), m.LootTableEntries,
                    (a, b) => Cmp(a.LootTableId, b.LootTableId, a.ItemId, b.ItemId),
                    x => { w.WriteInt32(x.LootTableId); w.WriteInt32(x.ItemId); w.WriteInt32(x.Weight); });

                w.WriteInt32(RuntimeSectionTag);
                Model(w, TagEntityState, nameof(EntityState), r.Entities,
                    (a, b) => a.EntityId.CompareTo(b.EntityId),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32(x.DefinitionId); w.WriteInt32((int)x.EntityType); w.WriteInt32(x.Level); w.WriteInt32(x.CurrentHp); w.WriteInt32(x.MaxHp); w.WriteInt32(x.CurrentMp); w.WriteInt32(x.MaxMp); w.WriteInt32(x.Attack); w.WriteInt32(x.Defense); w.WriteBool(x.IsAlive); });
                Model(w, TagTransformState, nameof(TransformState), r.Transforms,
                    (a, b) => a.EntityId.CompareTo(b.EntityId),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32(x.ZoneId); w.WriteSingle(x.PosX); w.WriteSingle(x.PosY); w.WriteSingle(x.PosZ); });

                var world = r.World;
                w.WriteInt32(TagWorldState);
                w.WriteInt32(1);
                w.WriteInt64(world.CurrentTick); w.WriteInt32(world.CurrentTurn); w.WriteUInt64(world.RandomState);
                w.WriteInt32(world.NextEntityId); w.WriteInt32(world.NextInventoryInstanceId); w.WriteInt32(world.NextStatusInstanceId);

                Model(w, TagInventoryEntry, nameof(InventoryEntry), r.Inventory,
                    (a, b) => a.InstanceId.CompareTo(b.InstanceId),
                    x => { w.WriteInt32(x.InstanceId); w.WriteInt32(x.OwnerId); w.WriteInt32(x.ItemId); w.WriteInt32(x.Quantity); w.WriteInt32(x.Durability); });
                Model(w, TagEquipmentState, nameof(EquipmentState), r.Equipment,
                    (a, b) => Cmp(a.EntityId, b.EntityId, (int)a.SlotType, (int)b.SlotType),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32((int)x.SlotType); w.WriteInt32(x.InstanceId); });
                Model(w, TagStatusInstance, nameof(StatusInstance), r.Statuses,
                    (a, b) => a.InstanceId.CompareTo(b.InstanceId),
                    x => { w.WriteInt32(x.InstanceId); w.WriteInt32(x.EntityId); w.WriteInt32(x.StatusId); w.WriteInt32(x.Stacks); w.WriteInt32(x.RemainingTicks); });
                Model(w, TagSkillState, nameof(SkillState), r.Skills,
                    (a, b) => Cmp(a.EntityId, b.EntityId, a.SkillId, b.SkillId),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32(x.SkillId); w.WriteInt32(x.RemainingCooldown); });
                Model(w, TagQuestState, nameof(QuestState), r.Quests,
                    (a, b) => Cmp(a.EntityId, b.EntityId, a.QuestId, b.QuestId),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32(x.QuestId); w.WriteInt32(x.Progress); w.WriteInt32((int)x.State); });
                Model(w, TagEntityRelation, nameof(EntityRelation), r.Relations,
                    (a, b) =>
                    {
                        int c = Cmp(a.SourceId, b.SourceId, a.TargetId, b.TargetId);
                        return c != 0 ? c : ((int)a.RelationType).CompareTo((int)b.RelationType);
                    },
                    x => { w.WriteInt32(x.SourceId); w.WriteInt32(x.TargetId); w.WriteInt32((int)x.RelationType); });
                Model(w, TagPartyMember, nameof(PartyMember), r.PartyMembers,
                    (a, b) => Cmp(a.PartyId, b.PartyId, a.EntityId, b.EntityId),
                    x => { w.WriteInt32(x.PartyId); w.WriteInt32(x.EntityId); w.WriteInt32((int)x.Role); });
                Model(w, TagEntityAttribute, nameof(EntityAttribute), r.Attributes,
                    (a, b) => Cmp(a.EntityId, b.EntityId, a.AttributeId, b.AttributeId),
                    x => { w.WriteInt32(x.EntityId); w.WriteInt32(x.AttributeId); w.WriteInt32((int)x.ValueType); w.WriteInt64(x.IntValue); w.WriteDouble(x.RealValue); w.WriteString(x.TextValue); });

                return w.FinishHex();
            }
        }

        static int Cmp(int a1, int b1, int a2, int b2)
        {
            int c = a1.CompareTo(b1);
            return c != 0 ? c : a2.CompareTo(b2);
        }

        static void Model<T>(CanonicalHashWriter w, int tag, string kind, IReadOnlyList<T> rows, Comparison<T> byKey, Action<T> write) where T : class
        {
            var sorted = new T[rows.Count];
            for (int i = 0; i < sorted.Length; i++)
                sorted[i] = rows[i] ?? throw new InvalidOperationException($"{kind} index {i}: null 행은 해시할 수 없다");
            Array.Sort(sorted, byKey);

            w.WriteInt32(tag);
            w.WriteInt32(sorted.Length);
            for (int i = 0; i < sorted.Length; i++)
            {
                if (i > 0 && byKey(sorted[i - 1], sorted[i]) == 0)
                    throw new InvalidOperationException($"{kind}: 중복 키가 있는 상태는 해시할 수 없다");
                write(sorted[i]);
            }
        }
    }
}
