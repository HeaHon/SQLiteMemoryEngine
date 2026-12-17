using System.Collections.Generic;
using Newtonsoft.Json;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    /// <summary>
    /// V2 논리 Dataset Manifest. enum은 선언 식별자 문자열, 수치는 JSON 정수로 기록한다.
    /// 작업 시각·절대 경로·OS 정보 같은 가변 메타데이터는 넣지 않는다.
    /// </summary>
    public sealed class DatasetManifest
    {
        public string DatasetId;            // "v2-" + 요청 SHA-256 (소문자 hex)
        public int SchemaVersion;
        public int GeneratorVersion;

        public int DataSeed;
        public string RuntimeScale;         // DataScale 식별자 (예: "S10K")
        public int RuntimeEntityCount;
        public string Complexity;           // DataComplexity 식별자 (예: "C2_Mid")
        public string MasterScale;          // MasterProfile 식별자 (예: "RuntimeDefaultV1")
        public string DistributionProfile;  // DistributionProfile 식별자 (예: "FixedV1")

        public LogicalRecordCounts LogicalRecordCounts;
        public DistributionSummary DistributionSummary;

        public string CanonicalStateHash;   // 생성 직후 상태의 SHA-256 (소문자 hex)
        public int CanonicalHashFormatVersion;

        // 물리 아티팩트 정보: Phase 2에서는 항상 null, Phase 3에서 기록한다.
        public string Shape;
        public string Format;
        public Dictionary<string, long> PhysicalRecordCounts;
        public long? DataSourceSize;

        // 물리 DB 레이아웃 버전. 논리 Manifest(null)에서는 직렬화하지 않아 Phase 2 JSON과 호환된다.
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public int? StorageSchemaVersion;

        /// <summary>JSON 왕복 깊은 복사. 원본 논리 Manifest를 변경하지 않고 아티팩트 정보를 덧붙일 때 사용한다.</summary>
        public DatasetManifest Clone() => FromJson(ToJson());

        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented);

        public static DatasetManifest FromJson(string json) => JsonConvert.DeserializeObject<DatasetManifest>(json);
    }

    /// <summary>모델별 실제 건수. 비활성 모델은 0. RuntimeTotal은 WorldState 1건을 포함한다.</summary>
    public sealed class LogicalRecordCounts
    {
        public int CharacterDefinition, ItemDefinition, ZoneDefinition, ItemTag, StatusDefinition, EffectDefinition,
            ItemEffectLink, SkillDefinition, SkillEffectLink, QuestDefinition, QuestReward, LootTableEntry;

        public int EntityState, TransformState, WorldState, InventoryEntry, EquipmentState, StatusInstance,
            SkillState, QuestState, EntityRelation, PartyMember, EntityAttribute;

        public int MasterTotal;
        public int RuntimeTotal;
        public bool RuntimeTotalIncludesWorldState = true;
    }

    public sealed class DistributionSummary
    {
        public ItemRarityCounts ItemRarity;

        /// <summary>인벤토리 크기 구간별 실제 소유자 수. C1은 해당 없음(null).</summary>
        public InventoryBucketCounts InventoryOwnersByBucket;

        public int? InventoryTotal;  // C1은 null
        public int? EquipmentTotal;  // C1은 null
    }

    public sealed class ItemRarityCounts
    {
        public int Common, Uncommon, Rare, Epic, Legendary;
    }

    /// <summary>Empty 0, Small 1~8, Normal 9~20, Large 21~40, Extreme 41~100.</summary>
    public sealed class InventoryBucketCounts
    {
        public int Empty, Small, Normal, Large, Extreme;
    }
}
