using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    /// <summary>
    /// SplitMix64 (64비트 상태 한 단어). 생성기 버전 1의 고정 PRNG.
    /// </summary>
    public struct SplitMix64
    {
        public ulong State;

        public SplitMix64(ulong state) { State = state; }

        /// <summary>논리 스트림의 초기 상태: Mix((streamId &lt;&lt; 32) | (uint)dataSeed).</summary>
        public static ulong StreamState(int streamId, int dataSeed) =>
            Mix(((ulong)(uint)streamId << 32) | unchecked((uint)dataSeed));

        public static SplitMix64 ForStream(int streamId, int dataSeed) => new SplitMix64(StreamState(streamId, dataSeed));

        public static ulong Mix(ulong z)
        {
            unchecked
            {
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public ulong Next()
        {
            unchecked { State += 0x9E3779B97F4A7C15UL; }
            return Mix(State);
        }

        /// <summary>균등 정수 [minInclusive, maxExclusive). 편향 구간을 버리는 거부 샘플링.</summary>
        public int NextInt(int minInclusive, int maxExclusive)
        {
            if (maxExclusive <= minInclusive)
                throw new ArgumentOutOfRangeException(nameof(maxExclusive), $"빈 범위 [{minInclusive}, {maxExclusive})");
            ulong bound = (ulong)((long)maxExclusive - minInclusive);
            ulong threshold = unchecked(0UL - bound) % bound;
            ulong r;
            do { r = Next(); } while (r < threshold);
            return (int)(minInclusive + (long)(r % bound));
        }

        /// <summary>Fisher–Yates, 마지막 인덱스에서 1까지 내려가는 고정 방향.</summary>
        public void Shuffle<T>(IList<T> list)
        {
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = NextInt(0, i + 1);
                var t = list[i]; list[i] = list[j]; list[j] = t;
            }
        }
    }

    public sealed class CanonicalGenerationResult
    {
        public CanonicalDataSet DataSet { get; }
        public DatasetManifest Manifest { get; }

        public CanonicalGenerationResult(CanonicalDataSet dataSet, DatasetManifest manifest)
        {
            DataSet = dataSet; Manifest = manifest;
        }
    }

    /// <summary>
    /// 결정론적 V2 Canonical 초기 상태 생성기. 같은 Spec이면 호출 순서·횟수·스레드·문화권과 무관하게 같은 결과를 낸다.
    /// </summary>
    public static class CanonicalDataGenerator
    {
        public const int GeneratorVersion = 1;
        public const string DatasetIdDomainTag = "SQLiteMemoryEngine.DatasetId.V1";

        // 스트림 ID (고정)
        public const int StreamMasterC1 = 1, StreamMasterC2 = 2, StreamMasterC3 = 3;
        public const int StreamRuntimeC1 = 11, StreamRuntimeC2 = 12, StreamRuntimeC3 = 13;
        public const int StreamWorldRandom = 21;

        // RuntimeDefaultV1 Master 수량
        public const int CharacterCount = 500, ItemCount = 5000, ZoneCount = 100;
        public const int StatusDefinitionCount = 100, EffectCount = 300;
        public const int SkillCount = 1000, QuestCount = 2000, LootTableGroupCount = 100, LootItemsPerGroup = 3;

        // 아이템 등급 카드 (Common..Legendary = 50/25/15/8/2%)
        static readonly int[] RarityCards = { 2500, 1250, 750, 400, 100 };

        // FixedV1 / C2·C3 Runtime 수량
        public const int FixedInventoryPerEntity = 12, StatusesPerEntity = 3;
        public const int SkillsPerEntity = 6, QuestsPerEntity = 3, RelationsPerEntity = 2, AttributesPerEntity = 8, MaxPartySize = 4;

        // WeightedV1 인벤토리 구간: (소유자 비율 %, 최소, 최대 포함)
        static readonly (int percent, int min, int max)[] InventoryBuckets =
        {
            (10, 0, 0), (40, 1, 8), (40, 9, 20), (9, 21, 40), (1, 41, 100),
        };

        // 가변 속성: 키 1~4는 모든 엔티티 공통 (Integer/Real/Text/Boolean), 나머지 4개는 EntityType별 고유 키.
        // Monster/Boss는 예약 키 5(LootTableId)를 포함한다.
        static readonly (int key, AttributeValueType type)[][] TypeAttributes =
        {
            null,
            /* Hero    */ new[] { (11, AttributeValueType.Integer), (12, AttributeValueType.Integer), (13, AttributeValueType.Integer), (14, AttributeValueType.Real) },
            /* Monster */ new[] { (EntityAttribute.LootTableAttributeId, AttributeValueType.Integer), (21, AttributeValueType.Integer), (22, AttributeValueType.Integer), (23, AttributeValueType.Real) },
            /* Npc     */ new[] { (31, AttributeValueType.Integer), (32, AttributeValueType.Integer), (33, AttributeValueType.Integer), (34, AttributeValueType.Boolean) },
            /* Boss    */ new[] { (EntityAttribute.LootTableAttributeId, AttributeValueType.Integer), (41, AttributeValueType.Integer), (42, AttributeValueType.Real), (43, AttributeValueType.Real) },
            /* Summon  */ new[] { (51, AttributeValueType.Integer), (52, AttributeValueType.Integer), (53, AttributeValueType.Boolean), (54, AttributeValueType.Text) },
        };

        /// <summary>생성 → 기존 검증기 → 논리 Manifest. 검증 이슈가 있으면 예외를 던지고 결과를 반환하지 않는다.</summary>
        public static CanonicalGenerationResult Generate(CanonicalDataSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec = spec.Clone();
            spec.Validate();
            return CreateResult(Build(spec), spec);
        }

        /// <summary>생성 요청과 일치하고 검증을 통과한 초기 데이터셋에만 Manifest를 만든다.</summary>
        public static CanonicalGenerationResult CreateResult(CanonicalDataSet data, CanonicalDataSpec spec)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec = spec.Clone();
            int expectedEntityCount = spec.RuntimeEntityCount;
            if (data.Complexity != spec.Complexity || data.Runtime.Entities.Count != expectedEntityCount)
                throw new InvalidOperationException(
                    $"Canonical 데이터가 생성 요청과 일치하지 않습니다. " +
                    $"Complexity 기대 {spec.Complexity}, 실제 {data.Complexity}. " +
                    $"Entity 수 기대 {expectedEntityCount}, 실제 {data.Runtime.Entities.Count}.");
            if (data.Runtime.World.RandomState != SplitMix64.StreamState(StreamWorldRandom, spec.DataSeed))
                throw new InvalidOperationException($"Canonical 초기 난수 상태가 DataSeed {spec.DataSeed}와 일치하지 않습니다.");

            var issues = CanonicalStateValidator.Validate(data);
            if (issues.Count > 0)
                throw new InvalidOperationException(
                    $"Canonical 생성 결과 검증 실패 ({spec}): {issues.Count}건. " +
                    string.Join("; ", issues.Take(20)) + (issues.Count > 20 ? " ..." : ""));

            return new CanonicalGenerationResult(data, BuildManifest(data, spec));
        }

        /// <summary>요청 기반 식별자. 도메인 태그, 스키마, 생성기 버전, MasterProfile, EntityCount, Complexity, Seed, Distribution 순.</summary>
        public static string ComputeDatasetId(CanonicalDataSpec spec)
        {
            if (spec == null) throw new ArgumentNullException(nameof(spec));
            spec.Validate();
            using (var w = new CanonicalHashWriter())
            {
                w.WriteString(DatasetIdDomainTag);
                w.WriteInt32(CanonicalDataSet.SchemaVersion);
                w.WriteInt32(GeneratorVersion);
                w.WriteInt32((int)spec.MasterProfile);
                w.WriteInt32(spec.RuntimeEntityCount);
                w.WriteInt32((int)spec.Complexity);
                w.WriteInt32(spec.DataSeed);
                w.WriteInt32((int)spec.Distribution);
                return "v2-" + w.FinishHex();
            }
        }

        // ---------------- 생성 ----------------

        static CanonicalDataSet Build(CanonicalDataSpec spec)
        {
            int n = spec.RuntimeEntityCount;
            int seed = spec.DataSeed;
            bool c2 = spec.Complexity >= DataComplexity.C2_Mid;
            bool c3 = spec.Complexity >= DataComplexity.C3_High;

            var mi = new MasterDataInput();
            BuildMasterC1(mi, SplitMix64.ForStream(StreamMasterC1, seed));
            if (c2) BuildMasterC2(mi, SplitMix64.ForStream(StreamMasterC2, seed));
            if (c3) BuildMasterC3(mi, SplitMix64.ForStream(StreamMasterC3, seed));

            // RandomState는 스트림 21의 초기 상태 값 그대로이며 생성 중 소비하지 않는다.
            var world = new WorldState(0L, 0, SplitMix64.StreamState(StreamWorldRandom, seed), n + 1, 1, 1);
            var rt = new RuntimeData(world);
            BuildRuntimeC1(rt, mi, n, SplitMix64.ForStream(StreamRuntimeC1, seed));
            if (c2)
            {
                BuildRuntimeC2(rt, mi, n, spec.Distribution, SplitMix64.ForStream(StreamRuntimeC2, seed));
                // 활성 키 공간 카운터 = 최댓값 + 1 (ID는 1부터 연속 할당)
                world.NextInventoryInstanceId = rt.Inventory.Count + 1;
                world.NextStatusInstanceId = rt.Statuses.Count + 1;
            }
            if (c3) BuildRuntimeC3(rt, mi, n, SplitMix64.ForStream(StreamRuntimeC3, seed));

            return new CanonicalDataSet(spec.Complexity, new MasterData(mi), rt);
        }

        static string Name(string prefix, int id) => prefix + id.ToString(CultureInfo.InvariantCulture);

        static void BuildMasterC1(MasterDataInput m, SplitMix64 rng)
        {
            for (int id = 1; id <= CharacterCount; id++)
            {
                var type = (EntityType)((id - 1) % 5 + 1);
                int hp = rng.NextInt(50, 1001);
                int mp = rng.NextInt(0, 301);
                int atk = rng.NextInt(1, 201);
                int def = rng.NextInt(0, 151);
                m.CharacterDefinitions.Add(new CharacterDefinition(id, Name("Character", id), type, hp, mp, atk, def));
            }

            var rarities = new List<ItemRarity>(ItemCount);
            for (int r = 0; r < RarityCards.Length; r++)
                for (int k = 0; k < RarityCards[r]; k++) rarities.Add((ItemRarity)(r + 1));
            rng.Shuffle(rarities);

            for (int id = 1; id <= ItemCount; id++)
            {
                var type = (ItemType)((id - 1) % 4 + 1);
                int price = rng.NextInt(1, 10001);
                int level = rng.NextInt(1, 101);
                int atk = type == ItemType.Weapon ? rng.NextInt(1, 201) : 0;
                int def = type == ItemType.Armor ? rng.NextInt(1, 151) : 0;
                m.ItemDefinitions.Add(new ItemDefinition(id, Name("Item", id), type, rarities[id - 1], price, level, atk, def));
            }

            for (int id = 1; id <= ZoneCount; id++)
            {
                var type = (ZoneType)((id - 1) % 2 + 1);
                m.ZoneDefinitions.Add(new ZoneDefinition(id, Name("Zone", id), type, rng.NextInt(1, 101)));
            }
        }

        static void BuildMasterC2(MasterDataInput m, SplitMix64 rng)
        {
            for (int id = 1; id <= ItemCount; id++)
                m.ItemTags.Add(new ItemTag(id, (ItemTagId)rng.NextInt(1, 4)));

            for (int id = 1; id <= StatusDefinitionCount; id++)
            {
                var type = (StatusType)rng.NextInt(1, 3);
                int maxStacks = rng.NextInt(1, 11);
                int duration = rng.NextInt(1, 601);
                m.StatusDefinitions.Add(new StatusDefinition(id, type, maxStacks, duration));
            }

            for (int id = 1; id <= EffectCount; id++)
            {
                var type = (EffectType)rng.NextInt(1, 4);
                m.EffectDefinitions.Add(new EffectDefinition(id, type, rng.NextInt(-100, 101)));
            }

            // 무기·방어구마다 효과 1개 (아이템 ID 오름차순)
            foreach (var item in m.ItemDefinitions)
                if (item.ItemType == ItemType.Weapon || item.ItemType == ItemType.Armor)
                    m.ItemEffectLinks.Add(new ItemEffectLink(item.ItemId, rng.NextInt(1, EffectCount + 1)));
        }

        static void BuildMasterC3(MasterDataInput m, SplitMix64 rng)
        {
            for (int id = 1; id <= SkillCount; id++)
            {
                int mp = rng.NextInt(0, 101);
                int cooldown = rng.NextInt(0, 601);
                var target = (TargetType)rng.NextInt(1, 4);
                m.SkillDefinitions.Add(new SkillDefinition(id, Name("Skill", id), mp, cooldown, target));
            }
            for (int id = 1; id <= SkillCount; id++)
                m.SkillEffectLinks.Add(new SkillEffectLink(id, rng.NextInt(1, EffectCount + 1)));

            for (int id = 1; id <= QuestCount; id++)
            {
                var type = (QuestType)rng.NextInt(1, 3);
                m.QuestDefinitions.Add(new QuestDefinition(id, Name("Quest", id), type, rng.NextInt(1, 101)));
            }
            for (int id = 1; id <= QuestCount; id++)
                m.QuestRewards.Add(new QuestReward(id, rng.NextInt(1, ItemCount + 1), rng.NextInt(1, 11)));

            var picked = new List<int>(LootItemsPerGroup);
            for (int group = 1; group <= LootTableGroupCount; group++)
            {
                PickDistinct(ref rng, 1, ItemCount + 1, LootItemsPerGroup, picked);
                foreach (var itemId in picked)
                    m.LootTableEntries.Add(new LootTableEntry(group, itemId, rng.NextInt(1, 101)));
            }
        }

        static void BuildRuntimeC1(RuntimeData r, MasterDataInput m, int n, SplitMix64 rng)
        {
            for (int id = 1; id <= n; id++)
            {
                var def = m.CharacterDefinitions[rng.NextInt(0, m.CharacterDefinitions.Count)];
                int level = rng.NextInt(1, 101);
                int hp = rng.NextInt(0, def.BaseHp + 1);
                int mp = rng.NextInt(0, def.BaseMp + 1);
                r.Entities.Add(new EntityState(id, def.DefinitionId, def.EntityType, level,
                    hp, def.BaseHp, mp, def.BaseMp, def.BaseAttack, def.BaseDefense, hp > 0));

                var zone = m.ZoneDefinitions[rng.NextInt(0, m.ZoneDefinitions.Count)];
                // 1/16 간격 좌표: float로 정확히 표현된다.
                float x = rng.NextInt(-10000, 10001) / 16f;
                float y = rng.NextInt(-10000, 10001) / 16f;
                float z = rng.NextInt(-10000, 10001) / 16f;
                r.Transforms.Add(new TransformState(id, zone.ZoneId, x, y, z));
            }
        }

        static void BuildRuntimeC2(RuntimeData r, MasterDataInput m, int n, DistributionProfile profile, SplitMix64 rng)
        {
            var weapons = m.ItemDefinitions.Where(i => i.ItemType == ItemType.Weapon).Select(i => i.ItemId).OrderBy(id => id).ToArray();
            var armors = m.ItemDefinitions.Where(i => i.ItemType == ItemType.Armor).Select(i => i.ItemId).OrderBy(id => id).ToArray();
            var items = m.ItemDefinitions; // ItemId 1..ItemCount 오름차순

            // WeightedV1: 구간 카드 N장을 정확한 비율로 만들고 셔플한다.
            int[] bucketOf = null;
            if (profile == DistributionProfile.WeightedV1)
            {
                var cards = new List<int>(n);
                for (int b = 0; b < InventoryBuckets.Length; b++)
                    for (int k = 0; k < n * InventoryBuckets[b].percent / 100; k++) cards.Add(b);
                if (cards.Count != n) throw new InvalidOperationException($"구간 배정 합계 {cards.Count} ≠ {n}");
                rng.Shuffle(cards);
                bucketOf = cards.ToArray();
            }

            int nextInventoryId = 1, nextStatusId = 1;
            var picked = new List<int>(StatusesPerEntity);
            for (int entity = 1; entity <= n; entity++)
            {
                int size;
                if (bucketOf == null) size = FixedInventoryPerEntity;
                else
                {
                    var bucket = InventoryBuckets[bucketOf[entity - 1]];
                    size = rng.NextInt(bucket.min, bucket.max + 1);
                }

                for (int slot = 0; slot < size; slot++)
                {
                    int instanceId = nextInventoryId++;
                    int itemId;
                    if (slot == 0) itemId = weapons[rng.NextInt(0, weapons.Length)];
                    else if (slot == 1) itemId = armors[rng.NextInt(0, armors.Length)];
                    else itemId = items[rng.NextInt(0, items.Count)].ItemId;

                    var type = items[itemId - 1].ItemType;
                    int quantity = type == ItemType.Weapon || type == ItemType.Armor ? 1 : rng.NextInt(1, 100);
                    int durability = rng.NextInt(0, 101);
                    r.Inventory.Add(new InventoryEntry(instanceId, entity, itemId, quantity, durability));

                    if (slot == 0) r.Equipment.Add(new EquipmentState(entity, SlotType.MainHand, instanceId));
                    else if (slot == 1) r.Equipment.Add(new EquipmentState(entity, SlotType.Body, instanceId));
                }

                PickDistinct(ref rng, 1, StatusDefinitionCount + 1, StatusesPerEntity, picked);
                foreach (var statusId in picked)
                {
                    var def = m.StatusDefinitions[statusId - 1];
                    r.Statuses.Add(new StatusInstance(nextStatusId++, entity, statusId, 1, def.DefaultDuration));
                }
            }
        }

        static void BuildRuntimeC3(RuntimeData r, MasterDataInput m, int n, SplitMix64 rng)
        {
            var picked = new List<int>(SkillsPerEntity);
            for (int entity = 1; entity <= n; entity++)
            {
                PickDistinct(ref rng, 1, SkillCount + 1, SkillsPerEntity, picked);
                foreach (var skillId in picked)
                    r.Skills.Add(new SkillState(entity, skillId, rng.NextInt(0, m.SkillDefinitions[skillId - 1].Cooldown + 1)));

                PickDistinct(ref rng, 1, QuestCount + 1, QuestsPerEntity, picked);
                foreach (var questId in picked)
                {
                    int required = m.QuestDefinitions[questId - 1].RequiredProgress;
                    r.Quests.Add(new QuestState(entity, questId, rng.NextInt(0, required), QuestProgressState.InProgress));
                }

                // ID 순환 순서의 다음 두 대상 (N ≥ 3이므로 자기 참조·중복 없음)
                for (int k = 1; k <= RelationsPerEntity; k++)
                {
                    int target = (entity - 1 + k) % n + 1;
                    r.Relations.Add(new EntityRelation(entity, target, (RelationType)rng.NextInt(1, 3)));
                }

                AddAttributes(r, r.Entities[entity - 1], ref rng);
            }

            // N/2명을 뽑아 최대 4인 파티로 묶고 각 파티 첫 멤버를 Leader로 둔다.
            var ids = new List<int>(n);
            for (int id = 1; id <= n; id++) ids.Add(id);
            rng.Shuffle(ids);
            int members = n / 2;
            for (int i = 0; i < members; i++)
                r.PartyMembers.Add(new PartyMember(i / MaxPartySize + 1, ids[i], i % MaxPartySize == 0 ? PartyRole.Leader : PartyRole.Member));
        }

        static void AddAttributes(RuntimeData r, EntityState e, ref SplitMix64 rng)
        {
            int id = e.EntityId;
            r.Attributes.Add(MakeAttribute(id, 1, AttributeValueType.Integer, ref rng));
            r.Attributes.Add(MakeAttribute(id, 2, AttributeValueType.Real, ref rng));
            r.Attributes.Add(MakeAttribute(id, 3, AttributeValueType.Text, ref rng));
            r.Attributes.Add(MakeAttribute(id, 4, AttributeValueType.Boolean, ref rng));
            foreach (var (key, type) in TypeAttributes[(int)e.EntityType])
            {
                if (key == EntityAttribute.LootTableAttributeId)
                    r.Attributes.Add(new EntityAttribute(id, key, AttributeValueType.Integer, rng.NextInt(1, LootTableGroupCount + 1), 0d, null));
                else
                    r.Attributes.Add(MakeAttribute(id, key, type, ref rng));
            }
        }

        // Phase 1 Typed Attribute 계약: 활성 슬롯 하나만 값, 비활성 숫자 0·텍스트 null. 0/false/빈 문자열도 생성될 수 있다.
        static EntityAttribute MakeAttribute(int entityId, int key, AttributeValueType type, ref SplitMix64 rng)
        {
            switch (type)
            {
                case AttributeValueType.Integer:
                    return new EntityAttribute(entityId, key, type, rng.NextInt(0, 1_000_001), 0d, null);
                case AttributeValueType.Real:
                    return new EntityAttribute(entityId, key, type, 0L, rng.NextInt(-10000, 10001) / 16d, null);
                case AttributeValueType.Text:
                    int v = rng.NextInt(0, 1000);
                    return new EntityAttribute(entityId, key, type, 0L, 0d, v == 0 ? "" : Name("T", v));
                case AttributeValueType.Boolean:
                    return new EntityAttribute(entityId, key, type, rng.NextInt(0, 2), 0d, null);
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        /// <summary>[min, maxExclusive)에서 서로 다른 count개를 뽑은 순서대로 result에 채운다 (거부 방식).</summary>
        static void PickDistinct(ref SplitMix64 rng, int min, int maxExclusive, int count, List<int> result)
        {
            if (maxExclusive - min < count) throw new ArgumentOutOfRangeException(nameof(count));
            result.Clear();
            while (result.Count < count)
            {
                int v = rng.NextInt(min, maxExclusive);
                if (!result.Contains(v)) result.Add(v);
            }
        }

        // ---------------- Manifest ----------------

        /// <summary>모델별 실제 논리 건수. 생성 Manifest와 저장소 역변환 검증이 같은 집계를 사용한다.</summary>
        public static LogicalRecordCounts CountRecords(CanonicalDataSet data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var m = data.Master;
            var r = data.Runtime;
            return new LogicalRecordCounts
            {
                CharacterDefinition = m.CharacterDefinitions.Count,
                ItemDefinition = m.ItemDefinitions.Count,
                ZoneDefinition = m.ZoneDefinitions.Count,
                ItemTag = m.ItemTags.Count,
                StatusDefinition = m.StatusDefinitions.Count,
                EffectDefinition = m.EffectDefinitions.Count,
                ItemEffectLink = m.ItemEffectLinks.Count,
                SkillDefinition = m.SkillDefinitions.Count,
                SkillEffectLink = m.SkillEffectLinks.Count,
                QuestDefinition = m.QuestDefinitions.Count,
                QuestReward = m.QuestRewards.Count,
                LootTableEntry = m.LootTableEntries.Count,
                EntityState = r.Entities.Count,
                TransformState = r.Transforms.Count,
                WorldState = 1,
                InventoryEntry = r.Inventory.Count,
                EquipmentState = r.Equipment.Count,
                StatusInstance = r.Statuses.Count,
                SkillState = r.Skills.Count,
                QuestState = r.Quests.Count,
                EntityRelation = r.Relations.Count,
                PartyMember = r.PartyMembers.Count,
                EntityAttribute = r.Attributes.Count,
                MasterTotal = m.TotalCount,
                RuntimeTotal = r.TotalCount,
            };
        }

        static DatasetManifest BuildManifest(CanonicalDataSet data, CanonicalDataSpec spec)
        {
            return new DatasetManifest
            {
                DatasetId = ComputeDatasetId(spec),
                SchemaVersion = CanonicalDataSet.SchemaVersion,
                GeneratorVersion = GeneratorVersion,
                DataSeed = spec.DataSeed,
                RuntimeScale = spec.RuntimeScale.ToString(),
                RuntimeEntityCount = spec.RuntimeEntityCount,
                Complexity = spec.Complexity.ToString(),
                MasterScale = spec.MasterProfile.ToString(),
                DistributionProfile = spec.Distribution.ToString(),
                LogicalRecordCounts = CountRecords(data),
                DistributionSummary = SummarizeDistribution(data, spec.Distribution),
                CanonicalStateHash = CanonicalStateHash.Compute(data),
                CanonicalHashFormatVersion = CanonicalStateHash.FormatVersion,
            };
        }

        internal static DistributionSummary SummarizeDistribution(CanonicalDataSet data, DistributionProfile distribution)
        {
            var m = data.Master;
            var r = data.Runtime;

            var rarity = new ItemRarityCounts();
            foreach (var item in m.ItemDefinitions)
            {
                switch (item.Rarity)
                {
                    case ItemRarity.Common: rarity.Common++; break;
                    case ItemRarity.Uncommon: rarity.Uncommon++; break;
                    case ItemRarity.Rare: rarity.Rare++; break;
                    case ItemRarity.Epic: rarity.Epic++; break;
                    case ItemRarity.Legendary: rarity.Legendary++; break;
                }
            }

            var summary = new DistributionSummary { ItemRarity = rarity };
            if (data.Complexity >= DataComplexity.C2_Mid)
            {
                var perOwner = new Dictionary<int, int>(r.Entities.Count);
                foreach (var inv in r.Inventory)
                {
                    perOwner.TryGetValue(inv.OwnerId, out int size);
                    perOwner[inv.OwnerId] = size + 1;
                }

                var buckets = new InventoryBucketCounts();
                foreach (var entity in r.Entities)
                {
                    perOwner.TryGetValue(entity.EntityId, out int size);
                    if (distribution == DistributionProfile.FixedV1 && size != FixedInventoryPerEntity)
                        throw new InvalidOperationException(
                            $"Entity {entity.EntityId}의 인벤토리 {size}건이 {distribution}과 일치하지 않습니다.");
                    if (size > InventoryBuckets[4].max)
                        throw new InvalidOperationException($"Entity {entity.EntityId}의 인벤토리 {size}건이 지원 구간을 초과합니다.");

                    if (size == 0) buckets.Empty++;
                    else if (size <= 8) buckets.Small++;
                    else if (size <= 20) buckets.Normal++;
                    else if (size <= 40) buckets.Large++;
                    else buckets.Extreme++;
                }

                if (distribution == DistributionProfile.WeightedV1)
                {
                    int[] actualCounts = { buckets.Empty, buckets.Small, buckets.Normal, buckets.Large, buckets.Extreme };
                    for (int i = 0; i < actualCounts.Length; i++)
                    {
                        var bucket = InventoryBuckets[i];
                        int expected = r.Entities.Count * bucket.percent / 100;
                        if (actualCounts[i] != expected)
                            throw new InvalidOperationException(
                                $"{distribution} 인벤토리 구간 {bucket.min}~{bucket.max}의 소유자 수가 일치하지 않습니다. " +
                                $"기대 {expected}, 실제 {actualCounts[i]}.");
                    }
                }

                summary.InventoryOwnersByBucket = buckets;
                summary.InventoryTotal = r.Inventory.Count;
                summary.EquipmentTotal = r.Equipment.Count;
            }

            return summary;
        }
    }
}
