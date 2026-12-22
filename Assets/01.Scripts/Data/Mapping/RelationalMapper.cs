using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>V2 Relational 테이블 정의. Columns 순서가 INSERT·SELECT·행 배열의 순서다.</summary>
    public sealed class RelationalTable
    {
        public readonly string Name;
        public readonly string[] Columns;
        public readonly string OrderBy;
        public readonly string Ddl;

        public RelationalTable(string name, string[] columns, string orderBy, string ddl)
        {
            Name = name; Columns = columns; OrderBy = orderBy; Ddl = ddl;
        }

        public string InsertSql => $"INSERT INTO {Name} ({string.Join(", ", Columns)}) VALUES ({string.Join(", ", Array.ConvertAll(Columns, _ => "?"))})";
        public string SelectSql => $"SELECT {string.Join(", ", Columns)} FROM {Name} ORDER BY {OrderBy}";
    }

    /// <summary>
    /// Canonical ↔ SQLite Relational 행 매핑 (StorageSchemaVersion 1).
    /// 행 값은 SQLite 저장 클래스와 같은 long/double/string/byte[]/null로 표현하고, 역변환에서 타입·범위를 엄격히 검사한다.
    /// </summary>
    public static class RelationalMapper
    {
        public const string ArtifactMetaTable = "v2_artifact_meta";

        public static readonly RelationalTable ArtifactMeta = new RelationalTable(ArtifactMetaTable,
            new[] { "id", "dataset_id", "canonical_state_hash", "schema_version", "generator_version", "hash_format_version", "storage_schema_version", "complexity", "shape", "format" },
            "id",
            @"CREATE TABLE v2_artifact_meta (
                id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                dataset_id TEXT NOT NULL,
                canonical_state_hash TEXT NOT NULL,
                schema_version INTEGER NOT NULL,
                generator_version INTEGER NOT NULL,
                hash_format_version INTEGER NOT NULL,
                storage_schema_version INTEGER NOT NULL,
                complexity TEXT NOT NULL,
                shape TEXT NOT NULL,
                format TEXT NOT NULL
            ) STRICT");

        // 부모 → 자식 삽입 순서 (정의 → Entity → 인벤토리·하위 상태 → 장비)
        public static readonly RelationalTable[] DataTables =
        {
            new RelationalTable("v2_character_definition",
                new[] { "definition_id", "name", "entity_type", "base_hp", "base_mp", "base_attack", "base_defense" }, "definition_id",
                @"CREATE TABLE v2_character_definition (
                    definition_id INTEGER NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL, entity_type INTEGER NOT NULL,
                    base_hp INTEGER NOT NULL, base_mp INTEGER NOT NULL, base_attack INTEGER NOT NULL, base_defense INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_item_definition",
                new[] { "item_id", "name", "item_type", "rarity", "price", "required_level", "base_attack", "base_defense" }, "item_id",
                @"CREATE TABLE v2_item_definition (
                    item_id INTEGER NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL, item_type INTEGER NOT NULL, rarity INTEGER NOT NULL, price INTEGER NOT NULL,
                    required_level INTEGER NOT NULL, base_attack INTEGER NOT NULL, base_defense INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_zone_definition",
                new[] { "zone_id", "name", "zone_type", "recommended_level" }, "zone_id",
                @"CREATE TABLE v2_zone_definition (
                    zone_id INTEGER NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL, zone_type INTEGER NOT NULL, recommended_level INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_item_tag",
                new[] { "item_id", "tag_id" }, "item_id, tag_id",
                @"CREATE TABLE v2_item_tag (
                    item_id INTEGER NOT NULL REFERENCES v2_item_definition (item_id),
                    tag_id INTEGER NOT NULL,
                    PRIMARY KEY (item_id, tag_id)
                ) STRICT"),
            new RelationalTable("v2_status_definition",
                new[] { "status_id", "status_type", "max_stacks", "default_duration" }, "status_id",
                @"CREATE TABLE v2_status_definition (
                    status_id INTEGER NOT NULL PRIMARY KEY,
                    status_type INTEGER NOT NULL, max_stacks INTEGER NOT NULL, default_duration INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_effect_definition",
                new[] { "effect_id", "effect_type", "value" }, "effect_id",
                @"CREATE TABLE v2_effect_definition (
                    effect_id INTEGER NOT NULL PRIMARY KEY,
                    effect_type INTEGER NOT NULL, value INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_item_effect_link",
                new[] { "item_id", "effect_id" }, "item_id, effect_id",
                @"CREATE TABLE v2_item_effect_link (
                    item_id INTEGER NOT NULL REFERENCES v2_item_definition (item_id),
                    effect_id INTEGER NOT NULL REFERENCES v2_effect_definition (effect_id),
                    PRIMARY KEY (item_id, effect_id)
                ) STRICT"),
            new RelationalTable("v2_skill_definition",
                new[] { "skill_id", "name", "mp_cost", "cooldown", "target_type" }, "skill_id",
                @"CREATE TABLE v2_skill_definition (
                    skill_id INTEGER NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL, mp_cost INTEGER NOT NULL, cooldown INTEGER NOT NULL, target_type INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_skill_effect_link",
                new[] { "skill_id", "effect_id" }, "skill_id, effect_id",
                @"CREATE TABLE v2_skill_effect_link (
                    skill_id INTEGER NOT NULL REFERENCES v2_skill_definition (skill_id),
                    effect_id INTEGER NOT NULL REFERENCES v2_effect_definition (effect_id),
                    PRIMARY KEY (skill_id, effect_id)
                ) STRICT"),
            new RelationalTable("v2_quest_definition",
                new[] { "quest_id", "name", "quest_type", "required_progress" }, "quest_id",
                @"CREATE TABLE v2_quest_definition (
                    quest_id INTEGER NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL, quest_type INTEGER NOT NULL, required_progress INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_quest_reward",
                new[] { "quest_id", "item_id", "quantity" }, "quest_id, item_id",
                @"CREATE TABLE v2_quest_reward (
                    quest_id INTEGER NOT NULL REFERENCES v2_quest_definition (quest_id),
                    item_id INTEGER NOT NULL REFERENCES v2_item_definition (item_id),
                    quantity INTEGER NOT NULL,
                    PRIMARY KEY (quest_id, item_id)
                ) STRICT"),
            new RelationalTable("v2_loot_table_entry",
                new[] { "loot_table_id", "item_id", "weight" }, "loot_table_id, item_id",
                @"CREATE TABLE v2_loot_table_entry (
                    loot_table_id INTEGER NOT NULL,
                    item_id INTEGER NOT NULL REFERENCES v2_item_definition (item_id),
                    weight INTEGER NOT NULL,
                    PRIMARY KEY (loot_table_id, item_id)
                ) STRICT"),
            new RelationalTable("v2_entity_state",
                new[] { "entity_id", "definition_id", "entity_type", "level", "current_hp", "max_hp", "current_mp", "max_mp", "attack", "defense", "is_alive" }, "entity_id",
                @"CREATE TABLE v2_entity_state (
                    entity_id INTEGER NOT NULL PRIMARY KEY,
                    definition_id INTEGER NOT NULL REFERENCES v2_character_definition (definition_id),
                    entity_type INTEGER NOT NULL, level INTEGER NOT NULL,
                    current_hp INTEGER NOT NULL, max_hp INTEGER NOT NULL, current_mp INTEGER NOT NULL, max_mp INTEGER NOT NULL,
                    attack INTEGER NOT NULL, defense INTEGER NOT NULL,
                    is_alive INTEGER NOT NULL CHECK (is_alive IN (0, 1))
                ) STRICT"),
            new RelationalTable("v2_transform_state",
                new[] { "entity_id", "zone_id", "pos_x", "pos_y", "pos_z" }, "entity_id",
                @"CREATE TABLE v2_transform_state (
                    entity_id INTEGER NOT NULL PRIMARY KEY REFERENCES v2_entity_state (entity_id),
                    zone_id INTEGER NOT NULL REFERENCES v2_zone_definition (zone_id),
                    pos_x REAL NOT NULL, pos_y REAL NOT NULL, pos_z REAL NOT NULL
                ) STRICT"),
            new RelationalTable("v2_world_state",
                new[] { "id", "current_tick", "current_turn", "random_state", "next_entity_id", "next_inventory_instance_id", "next_status_instance_id" }, "id",
                @"CREATE TABLE v2_world_state (
                    id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                    current_tick INTEGER NOT NULL, current_turn INTEGER NOT NULL,
                    random_state BLOB NOT NULL CHECK (length(random_state) = 8),
                    next_entity_id INTEGER NOT NULL, next_inventory_instance_id INTEGER NOT NULL, next_status_instance_id INTEGER NOT NULL
                ) STRICT"),
            new RelationalTable("v2_inventory_entry",
                new[] { "instance_id", "owner_id", "item_id", "quantity", "durability" }, "instance_id",
                @"CREATE TABLE v2_inventory_entry (
                    instance_id INTEGER NOT NULL PRIMARY KEY,
                    owner_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    item_id INTEGER NOT NULL REFERENCES v2_item_definition (item_id),
                    quantity INTEGER NOT NULL, durability INTEGER NOT NULL,
                    UNIQUE (owner_id, instance_id)
                ) STRICT"),
            new RelationalTable("v2_status_instance",
                new[] { "instance_id", "entity_id", "status_id", "stacks", "remaining_ticks" }, "instance_id",
                @"CREATE TABLE v2_status_instance (
                    instance_id INTEGER NOT NULL PRIMARY KEY,
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    status_id INTEGER NOT NULL REFERENCES v2_status_definition (status_id),
                    stacks INTEGER NOT NULL, remaining_ticks INTEGER NOT NULL
                ) STRICT"),
            // 장착자 = 소유자: (entity_id, instance_id)가 인벤토리의 UNIQUE(owner_id, instance_id)를 참조한다.
            new RelationalTable("v2_equipment_state",
                new[] { "entity_id", "slot_type", "instance_id" }, "entity_id, slot_type",
                @"CREATE TABLE v2_equipment_state (
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    slot_type INTEGER NOT NULL,
                    instance_id INTEGER NOT NULL UNIQUE,
                    PRIMARY KEY (entity_id, slot_type),
                    FOREIGN KEY (entity_id, instance_id) REFERENCES v2_inventory_entry (owner_id, instance_id)
                ) STRICT"),
            new RelationalTable("v2_skill_state",
                new[] { "entity_id", "skill_id", "remaining_cooldown" }, "entity_id, skill_id",
                @"CREATE TABLE v2_skill_state (
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    skill_id INTEGER NOT NULL REFERENCES v2_skill_definition (skill_id),
                    remaining_cooldown INTEGER NOT NULL,
                    PRIMARY KEY (entity_id, skill_id)
                ) STRICT"),
            new RelationalTable("v2_quest_state",
                new[] { "entity_id", "quest_id", "progress", "state" }, "entity_id, quest_id",
                @"CREATE TABLE v2_quest_state (
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    quest_id INTEGER NOT NULL REFERENCES v2_quest_definition (quest_id),
                    progress INTEGER NOT NULL, state INTEGER NOT NULL,
                    PRIMARY KEY (entity_id, quest_id)
                ) STRICT"),
            new RelationalTable("v2_entity_relation",
                new[] { "source_id", "target_id", "relation_type" }, "source_id, target_id, relation_type",
                @"CREATE TABLE v2_entity_relation (
                    source_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    target_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    relation_type INTEGER NOT NULL,
                    PRIMARY KEY (source_id, target_id, relation_type)
                ) STRICT"),
            new RelationalTable("v2_party_member",
                new[] { "party_id", "entity_id", "role" }, "party_id, entity_id",
                @"CREATE TABLE v2_party_member (
                    party_id INTEGER NOT NULL,
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    role INTEGER NOT NULL,
                    PRIMARY KEY (party_id, entity_id)
                ) STRICT"),
            new RelationalTable("v2_entity_attribute",
                new[] { "entity_id", "attribute_id", "value_type", "int_value", "real_value", "text_value" }, "entity_id, attribute_id",
                @"CREATE TABLE v2_entity_attribute (
                    entity_id INTEGER NOT NULL REFERENCES v2_entity_state (entity_id),
                    attribute_id INTEGER NOT NULL,
                    value_type INTEGER NOT NULL,
                    int_value INTEGER NOT NULL, real_value REAL NOT NULL, text_value TEXT,
                    PRIMARY KEY (entity_id, attribute_id)
                ) STRICT"),
        };

        /// <summary>헤더 + 23개 모델 테이블 (물리 테이블 24개).</summary>
        public static IEnumerable<RelationalTable> AllTables
        {
            get
            {
                yield return ArtifactMeta;
                foreach (var t in DataTables) yield return t;
            }
        }

        // ---------------- 헤더 ----------------

        public static object[] HeaderRow(V2ArtifactHeader h) => new object[]
        {
            1L, h.DatasetId, h.CanonicalStateHash, (long)h.SchemaVersion, (long)h.GeneratorVersion,
            (long)h.HashFormatVersion, (long)h.StorageSchemaVersion, h.Complexity, h.Shape, h.Format,
        };

        public static V2ArtifactHeader HeaderFromRows(IReadOnlyList<object[]> rows)
        {
            const string t = ArtifactMetaTable;
            if (rows.Count != 1) throw new FormatException($"{t}: 헤더 행 {rows.Count}건 (1건이어야 함)");
            var r = rows[0];
            if (L(r, 0, t, "id") != 1) throw new FormatException($"{t}.id ≠ 1");
            return new V2ArtifactHeader
            {
                DatasetId = S(r, 1, t, "dataset_id"),
                CanonicalStateHash = S(r, 2, t, "canonical_state_hash"),
                SchemaVersion = I(r, 3, t, "schema_version"),
                GeneratorVersion = I(r, 4, t, "generator_version"),
                HashFormatVersion = I(r, 5, t, "hash_format_version"),
                StorageSchemaVersion = I(r, 6, t, "storage_schema_version"),
                Complexity = S(r, 7, t, "complexity"),
                Shape = S(r, 8, t, "shape"),
                Format = S(r, 9, t, "format"),
            };
        }

        // ---------------- Canonical → 행 ----------------

        public static IEnumerable<object[]> ToRows(CanonicalDataSet d, RelationalTable table)
        {
            var m = d.Master;
            var r = d.Runtime;
            switch (table.Name)
            {
                case "v2_character_definition":
                    foreach (var x in m.CharacterDefinitions) yield return new object[] { x.DefinitionId, x.Name, (int)x.EntityType, x.BaseHp, x.BaseMp, x.BaseAttack, x.BaseDefense };
                    break;
                case "v2_item_definition":
                    foreach (var x in m.ItemDefinitions) yield return new object[] { x.ItemId, x.Name, (int)x.ItemType, (int)x.Rarity, x.Price, x.RequiredLevel, x.BaseAttack, x.BaseDefense };
                    break;
                case "v2_zone_definition":
                    foreach (var x in m.ZoneDefinitions) yield return new object[] { x.ZoneId, x.Name, (int)x.ZoneType, x.RecommendedLevel };
                    break;
                case "v2_item_tag":
                    foreach (var x in m.ItemTags) yield return new object[] { x.ItemId, (int)x.TagId };
                    break;
                case "v2_status_definition":
                    foreach (var x in m.StatusDefinitions) yield return new object[] { x.StatusId, (int)x.StatusType, x.MaxStacks, x.DefaultDuration };
                    break;
                case "v2_effect_definition":
                    foreach (var x in m.EffectDefinitions) yield return new object[] { x.EffectId, (int)x.EffectType, x.Value };
                    break;
                case "v2_item_effect_link":
                    foreach (var x in m.ItemEffectLinks) yield return new object[] { x.ItemId, x.EffectId };
                    break;
                case "v2_skill_definition":
                    foreach (var x in m.SkillDefinitions) yield return new object[] { x.SkillId, x.Name, x.MpCost, x.Cooldown, (int)x.TargetType };
                    break;
                case "v2_skill_effect_link":
                    foreach (var x in m.SkillEffectLinks) yield return new object[] { x.SkillId, x.EffectId };
                    break;
                case "v2_quest_definition":
                    foreach (var x in m.QuestDefinitions) yield return new object[] { x.QuestId, x.Name, (int)x.QuestType, x.RequiredProgress };
                    break;
                case "v2_quest_reward":
                    foreach (var x in m.QuestRewards) yield return new object[] { x.QuestId, x.ItemId, x.Quantity };
                    break;
                case "v2_loot_table_entry":
                    foreach (var x in m.LootTableEntries) yield return new object[] { x.LootTableId, x.ItemId, x.Weight };
                    break;
                case "v2_entity_state":
                    foreach (var x in r.Entities) yield return new object[] { x.EntityId, x.DefinitionId, (int)x.EntityType, x.Level, x.CurrentHp, x.MaxHp, x.CurrentMp, x.MaxMp, x.Attack, x.Defense, x.IsAlive };
                    break;
                case "v2_transform_state":
                    // float → double 변환은 정확하다.
                    foreach (var x in r.Transforms) yield return new object[] { x.EntityId, x.ZoneId, (double)x.PosX, (double)x.PosY, (double)x.PosZ };
                    break;
                case "v2_world_state":
                {
                    var w = r.World;
                    var bytes = new byte[8];
                    BinaryPrimitives.WriteUInt64LittleEndian(bytes, w.RandomState);
                    yield return new object[] { 1, w.CurrentTick, w.CurrentTurn, bytes, w.NextEntityId, w.NextInventoryInstanceId, w.NextStatusInstanceId };
                    break;
                }
                case "v2_inventory_entry":
                    foreach (var x in r.Inventory) yield return new object[] { x.InstanceId, x.OwnerId, x.ItemId, x.Quantity, x.Durability };
                    break;
                case "v2_status_instance":
                    foreach (var x in r.Statuses) yield return new object[] { x.InstanceId, x.EntityId, x.StatusId, x.Stacks, x.RemainingTicks };
                    break;
                case "v2_equipment_state":
                    foreach (var x in r.Equipment) yield return new object[] { x.EntityId, (int)x.SlotType, x.InstanceId };
                    break;
                case "v2_skill_state":
                    foreach (var x in r.Skills) yield return new object[] { x.EntityId, x.SkillId, x.RemainingCooldown };
                    break;
                case "v2_quest_state":
                    foreach (var x in r.Quests) yield return new object[] { x.EntityId, x.QuestId, x.Progress, (int)x.State };
                    break;
                case "v2_entity_relation":
                    foreach (var x in r.Relations) yield return new object[] { x.SourceId, x.TargetId, (int)x.RelationType };
                    break;
                case "v2_party_member":
                    foreach (var x in r.PartyMembers) yield return new object[] { x.PartyId, x.EntityId, (int)x.Role };
                    break;
                case "v2_entity_attribute":
                    foreach (var x in r.Attributes) yield return new object[] { x.EntityId, x.AttributeId, (int)x.ValueType, x.IntValue, x.RealValue, x.TextValue };
                    break;
                default:
                    throw new ArgumentException($"알 수 없는 테이블 {table.Name}", nameof(table));
            }
        }

        // ---------------- 행 → Canonical ----------------

        /// <summary>23개 모델 테이블의 실제 행으로 Canonical 상태를 복원한다. 누락 테이블·타입 불일치는 FormatException.</summary>
        public static CanonicalDataSet FromRows(DataComplexity complexity, IReadOnlyDictionary<string, List<object[]>> rows)
        {
            List<object[]> Rows(string name)
            {
                if (!rows.TryGetValue(name, out var list) || list == null) throw new FormatException($"테이블 {name} 없음");
                return list;
            }

            var mi = new MasterDataInput();
            string t;

            t = "v2_character_definition";
            foreach (var x in Rows(t)) mi.CharacterDefinitions.Add(new CharacterDefinition(I(x, 0, t, "definition_id"), S(x, 1, t, "name"), (EntityType)I(x, 2, t, "entity_type"), I(x, 3, t, "base_hp"), I(x, 4, t, "base_mp"), I(x, 5, t, "base_attack"), I(x, 6, t, "base_defense")));
            t = "v2_item_definition";
            foreach (var x in Rows(t)) mi.ItemDefinitions.Add(new ItemDefinition(I(x, 0, t, "item_id"), S(x, 1, t, "name"), (ItemType)I(x, 2, t, "item_type"), (ItemRarity)I(x, 3, t, "rarity"), I(x, 4, t, "price"), I(x, 5, t, "required_level"), I(x, 6, t, "base_attack"), I(x, 7, t, "base_defense")));
            t = "v2_zone_definition";
            foreach (var x in Rows(t)) mi.ZoneDefinitions.Add(new ZoneDefinition(I(x, 0, t, "zone_id"), S(x, 1, t, "name"), (ZoneType)I(x, 2, t, "zone_type"), I(x, 3, t, "recommended_level")));
            t = "v2_item_tag";
            foreach (var x in Rows(t)) mi.ItemTags.Add(new ItemTag(I(x, 0, t, "item_id"), (ItemTagId)I(x, 1, t, "tag_id")));
            t = "v2_status_definition";
            foreach (var x in Rows(t)) mi.StatusDefinitions.Add(new StatusDefinition(I(x, 0, t, "status_id"), (StatusType)I(x, 1, t, "status_type"), I(x, 2, t, "max_stacks"), I(x, 3, t, "default_duration")));
            t = "v2_effect_definition";
            foreach (var x in Rows(t)) mi.EffectDefinitions.Add(new EffectDefinition(I(x, 0, t, "effect_id"), (EffectType)I(x, 1, t, "effect_type"), I(x, 2, t, "value")));
            t = "v2_item_effect_link";
            foreach (var x in Rows(t)) mi.ItemEffectLinks.Add(new ItemEffectLink(I(x, 0, t, "item_id"), I(x, 1, t, "effect_id")));
            t = "v2_skill_definition";
            foreach (var x in Rows(t)) mi.SkillDefinitions.Add(new SkillDefinition(I(x, 0, t, "skill_id"), S(x, 1, t, "name"), I(x, 2, t, "mp_cost"), I(x, 3, t, "cooldown"), (TargetType)I(x, 4, t, "target_type")));
            t = "v2_skill_effect_link";
            foreach (var x in Rows(t)) mi.SkillEffectLinks.Add(new SkillEffectLink(I(x, 0, t, "skill_id"), I(x, 1, t, "effect_id")));
            t = "v2_quest_definition";
            foreach (var x in Rows(t)) mi.QuestDefinitions.Add(new QuestDefinition(I(x, 0, t, "quest_id"), S(x, 1, t, "name"), (QuestType)I(x, 2, t, "quest_type"), I(x, 3, t, "required_progress")));
            t = "v2_quest_reward";
            foreach (var x in Rows(t)) mi.QuestRewards.Add(new QuestReward(I(x, 0, t, "quest_id"), I(x, 1, t, "item_id"), I(x, 2, t, "quantity")));
            t = "v2_loot_table_entry";
            foreach (var x in Rows(t)) mi.LootTableEntries.Add(new LootTableEntry(I(x, 0, t, "loot_table_id"), I(x, 1, t, "item_id"), I(x, 2, t, "weight")));

            t = "v2_world_state";
            var worldRows = Rows(t);
            if (worldRows.Count != 1) throw new FormatException($"{t}: {worldRows.Count}건 (1건이어야 함)");
            var wr = worldRows[0];
            if (L(wr, 0, t, "id") != 1) throw new FormatException($"{t}.id ≠ 1");
            var random = Blob(wr, 3, t, "random_state");
            if (random.Length != 8) throw new FormatException($"{t}.random_state 길이 {random.Length} (8이어야 함)");
            var rt = new RuntimeData(new WorldState(L(wr, 1, t, "current_tick"), I(wr, 2, t, "current_turn"), BinaryPrimitives.ReadUInt64LittleEndian(random),
                I(wr, 4, t, "next_entity_id"), I(wr, 5, t, "next_inventory_instance_id"), I(wr, 6, t, "next_status_instance_id")));

            t = "v2_entity_state";
            foreach (var x in Rows(t)) rt.Entities.Add(new EntityState(I(x, 0, t, "entity_id"), I(x, 1, t, "definition_id"), (EntityType)I(x, 2, t, "entity_type"), I(x, 3, t, "level"), I(x, 4, t, "current_hp"), I(x, 5, t, "max_hp"), I(x, 6, t, "current_mp"), I(x, 7, t, "max_mp"), I(x, 8, t, "attack"), I(x, 9, t, "defense"), B(x, 10, t, "is_alive")));
            t = "v2_transform_state";
            foreach (var x in Rows(t)) rt.Transforms.Add(new TransformState(I(x, 0, t, "entity_id"), I(x, 1, t, "zone_id"), F(x, 2, t, "pos_x"), F(x, 3, t, "pos_y"), F(x, 4, t, "pos_z")));
            t = "v2_inventory_entry";
            foreach (var x in Rows(t)) rt.Inventory.Add(new InventoryEntry(I(x, 0, t, "instance_id"), I(x, 1, t, "owner_id"), I(x, 2, t, "item_id"), I(x, 3, t, "quantity"), I(x, 4, t, "durability")));
            t = "v2_status_instance";
            foreach (var x in Rows(t)) rt.Statuses.Add(new StatusInstance(I(x, 0, t, "instance_id"), I(x, 1, t, "entity_id"), I(x, 2, t, "status_id"), I(x, 3, t, "stacks"), I(x, 4, t, "remaining_ticks")));
            t = "v2_equipment_state";
            foreach (var x in Rows(t)) rt.Equipment.Add(new EquipmentState(I(x, 0, t, "entity_id"), (SlotType)I(x, 1, t, "slot_type"), I(x, 2, t, "instance_id")));
            t = "v2_skill_state";
            foreach (var x in Rows(t)) rt.Skills.Add(new SkillState(I(x, 0, t, "entity_id"), I(x, 1, t, "skill_id"), I(x, 2, t, "remaining_cooldown")));
            t = "v2_quest_state";
            foreach (var x in Rows(t)) rt.Quests.Add(new QuestState(I(x, 0, t, "entity_id"), I(x, 1, t, "quest_id"), I(x, 2, t, "progress"), (QuestProgressState)I(x, 3, t, "state")));
            t = "v2_entity_relation";
            foreach (var x in Rows(t)) rt.Relations.Add(new EntityRelation(I(x, 0, t, "source_id"), I(x, 1, t, "target_id"), (RelationType)I(x, 2, t, "relation_type")));
            t = "v2_party_member";
            foreach (var x in Rows(t)) rt.PartyMembers.Add(new PartyMember(I(x, 0, t, "party_id"), I(x, 1, t, "entity_id"), (PartyRole)I(x, 2, t, "role")));
            t = "v2_entity_attribute";
            foreach (var x in Rows(t)) rt.Attributes.Add(new EntityAttribute(I(x, 0, t, "entity_id"), I(x, 1, t, "attribute_id"), (AttributeValueType)I(x, 2, t, "value_type"), L(x, 3, t, "int_value"), D(x, 4, t, "real_value"), SN(x, 5, t, "text_value")));

            return new CanonicalDataSet(complexity, new MasterData(mi), rt);
        }

        // ---------------- 엄격한 값 접근자 ----------------

        static object V(object[] row, int i, string t, string c)
        {
            if (row == null || i >= row.Length) throw new FormatException($"{t}.{c}: 컬럼 없음");
            return row[i];
        }

        static long L(object[] row, int i, string t, string c) =>
            V(row, i, t, c) is long v ? v : throw new FormatException($"{t}.{c}: INTEGER가 아님 ({Describe(row[i])})");

        static int I(object[] row, int i, string t, string c)
        {
            long v = L(row, i, t, c);
            if (v < int.MinValue || v > int.MaxValue) throw new FormatException($"{t}.{c}: int 범위 밖 {v}");
            return (int)v;
        }

        static bool B(object[] row, int i, string t, string c)
        {
            long v = L(row, i, t, c);
            if (v != 0 && v != 1) throw new FormatException($"{t}.{c}: Boolean은 0/1이어야 함 ({v})");
            return v == 1;
        }

        static double D(object[] row, int i, string t, string c) =>
            V(row, i, t, c) is double v ? v : throw new FormatException($"{t}.{c}: REAL이 아님 ({Describe(row[i])})");

        static float F(object[] row, int i, string t, string c)
        {
            double v = D(row, i, t, c);
            float f = (float)v;
            if (!double.IsFinite(v) || (double)f != v) throw new FormatException($"{t}.{c}: float로 손실 없이 복원할 수 없음 ({v:R})");
            return f;
        }

        static string S(object[] row, int i, string t, string c) =>
            V(row, i, t, c) is string v ? v : throw new FormatException($"{t}.{c}: TEXT가 아님 ({Describe(row[i])})");

        static string SN(object[] row, int i, string t, string c)
        {
            var v = V(row, i, t, c);
            if (v == null) return null;
            return v as string ?? throw new FormatException($"{t}.{c}: TEXT/NULL이 아님 ({Describe(v)})");
        }

        static byte[] Blob(object[] row, int i, string t, string c) =>
            V(row, i, t, c) is byte[] v ? v : throw new FormatException($"{t}.{c}: BLOB이 아님 ({Describe(row[i])})");

        static string Describe(object v) => v == null ? "NULL" : v.GetType().Name;
    }
}
