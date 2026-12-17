using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// Canonical ↔ LiteDB Document 매핑 (StorageSchemaVersion 1).
    /// Master는 모델별 독립 컬렉션, Runtime은 Entity 루트 문서 하나에 소유 상태를 중첩한다.
    /// BSON 타입을 명시적으로 쓰고 읽으며, 누락 필드에 기본값을 적용하지 않는다.
    /// </summary>
    public static class DocumentMapper
    {
        public const string EntitiesCollection = "v2_entities";
        public const string WorldCollection = "v2_world_state";
        public const string ArtifactMetaCollection = "v2_artifact_meta";

        // SQLite 테이블과 같은 이름의 Master 컬렉션 (명세 §6.1 순서)
        public static readonly string[] MasterCollections =
        {
            "v2_character_definition", "v2_item_definition", "v2_zone_definition", "v2_item_tag",
            "v2_status_definition", "v2_effect_definition", "v2_item_effect_link", "v2_skill_definition",
            "v2_skill_effect_link", "v2_quest_definition", "v2_quest_reward", "v2_loot_table_entry",
        };

        /// <summary>헤더 + Master 12 + Entity + WorldState.</summary>
        public static IEnumerable<string> AllCollections
        {
            get
            {
                yield return ArtifactMetaCollection;
                foreach (var c in MasterCollections) yield return c;
                yield return EntitiesCollection;
                yield return WorldCollection;
            }
        }

        // ---------------- 헤더 ----------------

        public static BsonDocument HeaderDocument(V2ArtifactHeader h) => new BsonDocument
        {
            ["_id"] = new BsonValue(1),
            ["dataset_id"] = new BsonValue(h.DatasetId),
            ["canonical_state_hash"] = new BsonValue(h.CanonicalStateHash),
            ["schema_version"] = new BsonValue(h.SchemaVersion),
            ["generator_version"] = new BsonValue(h.GeneratorVersion),
            ["hash_format_version"] = new BsonValue(h.HashFormatVersion),
            ["storage_schema_version"] = new BsonValue(h.StorageSchemaVersion),
            ["complexity"] = new BsonValue(h.Complexity),
            ["shape"] = new BsonValue(h.Shape),
            ["format"] = new BsonValue(h.Format),
        };

        public static V2ArtifactHeader HeaderFromDocuments(IReadOnlyList<BsonDocument> docs)
        {
            const string c = ArtifactMetaCollection;
            if (docs.Count != 1) throw new FormatException($"{c}: 헤더 문서 {docs.Count}건 (1건이어야 함)");
            var d = docs[0];
            if (I32(d, "_id", c) != 1) throw new FormatException($"{c}._id ≠ 1");
            return new V2ArtifactHeader
            {
                DatasetId = Str(d, "dataset_id", c),
                CanonicalStateHash = Str(d, "canonical_state_hash", c),
                SchemaVersion = I32(d, "schema_version", c),
                GeneratorVersion = I32(d, "generator_version", c),
                HashFormatVersion = I32(d, "hash_format_version", c),
                StorageSchemaVersion = I32(d, "storage_schema_version", c),
                Complexity = Str(d, "complexity", c),
                Shape = Str(d, "shape", c),
                Format = Str(d, "format", c),
            };
        }

        // ---------------- Canonical → 문서 ----------------

        /// <summary>
        /// 컬렉션 이름 → 문서 목록. 소유 Entity가 없는 Runtime 행은 Document 형태로 표현할 수 없으므로 예외를 던진다.
        /// </summary>
        public static Dictionary<string, List<BsonDocument>> ToDocuments(CanonicalDataSet d)
        {
            var m = d.Master;
            var r = d.Runtime;
            var result = new Dictionary<string, List<BsonDocument>>();
            List<BsonDocument> Coll(string name) => result.TryGetValue(name, out var l) ? l : result[name] = new List<BsonDocument>();

            foreach (var x in m.CharacterDefinitions)
                Coll("v2_character_definition").Add(new BsonDocument { ["_id"] = x.DefinitionId, ["name"] = Text(x.Name), ["entity_type"] = (int)x.EntityType, ["base_hp"] = x.BaseHp, ["base_mp"] = x.BaseMp, ["base_attack"] = x.BaseAttack, ["base_defense"] = x.BaseDefense });
            foreach (var x in m.ItemDefinitions)
                Coll("v2_item_definition").Add(new BsonDocument { ["_id"] = x.ItemId, ["name"] = Text(x.Name), ["item_type"] = (int)x.ItemType, ["rarity"] = (int)x.Rarity, ["price"] = x.Price, ["required_level"] = x.RequiredLevel, ["base_attack"] = x.BaseAttack, ["base_defense"] = x.BaseDefense });
            foreach (var x in m.ZoneDefinitions)
                Coll("v2_zone_definition").Add(new BsonDocument { ["_id"] = x.ZoneId, ["name"] = Text(x.Name), ["zone_type"] = (int)x.ZoneType, ["recommended_level"] = x.RecommendedLevel });
            foreach (var x in m.ItemTags)
                Coll("v2_item_tag").Add(new BsonDocument { ["_id"] = CompositeId(x.ItemId, (int)x.TagId), ["item_id"] = x.ItemId, ["tag_id"] = (int)x.TagId });
            foreach (var x in m.StatusDefinitions)
                Coll("v2_status_definition").Add(new BsonDocument { ["_id"] = x.StatusId, ["status_type"] = (int)x.StatusType, ["max_stacks"] = x.MaxStacks, ["default_duration"] = x.DefaultDuration });
            foreach (var x in m.EffectDefinitions)
                Coll("v2_effect_definition").Add(new BsonDocument { ["_id"] = x.EffectId, ["effect_type"] = (int)x.EffectType, ["value"] = x.Value });
            foreach (var x in m.ItemEffectLinks)
                Coll("v2_item_effect_link").Add(new BsonDocument { ["_id"] = CompositeId(x.ItemId, x.EffectId), ["item_id"] = x.ItemId, ["effect_id"] = x.EffectId });
            foreach (var x in m.SkillDefinitions)
                Coll("v2_skill_definition").Add(new BsonDocument { ["_id"] = x.SkillId, ["name"] = Text(x.Name), ["mp_cost"] = x.MpCost, ["cooldown"] = x.Cooldown, ["target_type"] = (int)x.TargetType });
            foreach (var x in m.SkillEffectLinks)
                Coll("v2_skill_effect_link").Add(new BsonDocument { ["_id"] = CompositeId(x.SkillId, x.EffectId), ["skill_id"] = x.SkillId, ["effect_id"] = x.EffectId });
            foreach (var x in m.QuestDefinitions)
                Coll("v2_quest_definition").Add(new BsonDocument { ["_id"] = x.QuestId, ["name"] = Text(x.Name), ["quest_type"] = (int)x.QuestType, ["required_progress"] = x.RequiredProgress });
            foreach (var x in m.QuestRewards)
                Coll("v2_quest_reward").Add(new BsonDocument { ["_id"] = CompositeId(x.QuestId, x.ItemId), ["quest_id"] = x.QuestId, ["item_id"] = x.ItemId, ["quantity"] = x.Quantity });
            foreach (var x in m.LootTableEntries)
                Coll("v2_loot_table_entry").Add(new BsonDocument { ["_id"] = CompositeId(x.LootTableId, x.ItemId), ["loot_table_id"] = x.LootTableId, ["item_id"] = x.ItemId, ["weight"] = x.Weight });

            // Entity 루트: 실제 EntityId를 키로 묶는다 (비연속 ID 지원).
            var roots = new Dictionary<int, BsonDocument>();
            var entities = Coll(EntitiesCollection);
            foreach (var e in r.Entities)
            {
                var doc = new BsonDocument
                {
                    ["_id"] = e.EntityId,
                    ["definition_id"] = e.DefinitionId,
                    ["entity_type"] = (int)e.EntityType,
                    ["level"] = e.Level,
                    ["stats"] = new BsonDocument
                    {
                        ["current_hp"] = e.CurrentHp, ["max_hp"] = e.MaxHp, ["current_mp"] = e.CurrentMp, ["max_mp"] = e.MaxMp,
                        ["attack"] = e.Attack, ["defense"] = e.Defense, ["is_alive"] = e.IsAlive,
                    },
                    ["transform"] = BsonValue.Null,
                    ["inventory"] = new BsonArray(), ["equipment"] = new BsonArray(), ["statuses"] = new BsonArray(),
                    ["skills"] = new BsonArray(), ["quests"] = new BsonArray(), ["relations"] = new BsonArray(),
                    ["party_memberships"] = new BsonArray(), ["attributes"] = new BsonArray(),
                };
                if (roots.ContainsKey(e.EntityId)) throw new InvalidOperationException($"EntityState({e.EntityId}) 중복: Document 루트를 만들 수 없음");
                roots.Add(e.EntityId, doc);
                entities.Add(doc);
            }

            BsonDocument Root(int entityId, string kind)
            {
                if (roots.TryGetValue(entityId, out var doc)) return doc;
                throw new InvalidOperationException($"{kind}: 소유 EntityState({entityId})가 없어 Document 형태로 표현할 수 없음");
            }

            foreach (var x in r.Transforms)
            {
                var root = Root(x.EntityId, nameof(TransformState));
                if (!root["transform"].IsNull) throw new InvalidOperationException($"TransformState({x.EntityId}) 중복");
                // float → double 변환은 정확하다.
                root["transform"] = new BsonDocument { ["zone_id"] = x.ZoneId, ["pos_x"] = (double)x.PosX, ["pos_y"] = (double)x.PosY, ["pos_z"] = (double)x.PosZ };
            }
            foreach (var x in r.Inventory)
                Root(x.OwnerId, nameof(InventoryEntry))["inventory"].AsArray.Add(new BsonDocument { ["instance_id"] = x.InstanceId, ["item_id"] = x.ItemId, ["quantity"] = x.Quantity, ["durability"] = x.Durability });
            foreach (var x in r.Equipment)
                Root(x.EntityId, nameof(EquipmentState))["equipment"].AsArray.Add(new BsonDocument { ["slot_type"] = (int)x.SlotType, ["instance_id"] = x.InstanceId });
            foreach (var x in r.Statuses)
                Root(x.EntityId, nameof(StatusInstance))["statuses"].AsArray.Add(new BsonDocument { ["instance_id"] = x.InstanceId, ["status_id"] = x.StatusId, ["stacks"] = x.Stacks, ["remaining_ticks"] = x.RemainingTicks });
            foreach (var x in r.Skills)
                Root(x.EntityId, nameof(SkillState))["skills"].AsArray.Add(new BsonDocument { ["skill_id"] = x.SkillId, ["remaining_cooldown"] = x.RemainingCooldown });
            foreach (var x in r.Quests)
                Root(x.EntityId, nameof(QuestState))["quests"].AsArray.Add(new BsonDocument { ["quest_id"] = x.QuestId, ["progress"] = x.Progress, ["state"] = (int)x.State });
            // 관계는 SourceId 루트에만 저장한다.
            foreach (var x in r.Relations)
                Root(x.SourceId, nameof(EntityRelation))["relations"].AsArray.Add(new BsonDocument { ["target_id"] = x.TargetId, ["relation_type"] = (int)x.RelationType });
            foreach (var x in r.PartyMembers)
                Root(x.EntityId, nameof(PartyMember))["party_memberships"].AsArray.Add(new BsonDocument { ["party_id"] = x.PartyId, ["role"] = (int)x.Role });
            foreach (var x in r.Attributes)
                Root(x.EntityId, nameof(EntityAttribute))["attributes"].AsArray.Add(new BsonDocument
                {
                    ["attribute_id"] = x.AttributeId, ["value_type"] = (int)x.ValueType,
                    ["int_value"] = new BsonValue(x.IntValue), ["real_value"] = new BsonValue(x.RealValue), ["text_value"] = Text(x.TextValue),
                });

            var w = r.World;
            var random = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(random, w.RandomState);
            Coll(WorldCollection).Add(new BsonDocument
            {
                ["_id"] = 1,
                ["current_tick"] = new BsonValue(w.CurrentTick),
                ["current_turn"] = w.CurrentTurn,
                ["random_state"] = new BsonValue(random),
                ["next_entity_id"] = w.NextEntityId,
                ["next_inventory_instance_id"] = w.NextInventoryInstanceId,
                ["next_status_instance_id"] = w.NextStatusInstanceId,
            });
            return result;
        }

        /// <summary>복합 키 Master의 _id: 양수 ID를 키 순서대로 10자리 ASCII 십진수로 이어 붙인다.</summary>
        public static string CompositeId(params int[] parts)
        {
            var chars = new char[parts.Length * 10];
            for (int p = 0; p < parts.Length; p++)
            {
                if (parts[p] <= 0) throw new InvalidOperationException($"복합 키 구성 ID는 양수여야 함 ({parts[p]})");
                parts[p].ToString("D10", CultureInfo.InvariantCulture).CopyTo(0, chars, p * 10, 10);
            }
            return new string(chars);
        }

        static BsonValue Text(string s) => s == null ? BsonValue.Null : new BsonValue(s);

        // ---------------- 문서 → Canonical ----------------

        /// <summary>실제 저장된 문서로 Canonical 상태를 복원한다. 타입·필드 누락은 FormatException.</summary>
        public static CanonicalDataSet FromDocuments(DataComplexity complexity, IReadOnlyDictionary<string, List<BsonDocument>> docs)
        {
            List<BsonDocument> Docs(string name) => docs.TryGetValue(name, out var l) && l != null ? l : throw new FormatException($"컬렉션 {name} 없음");

            var mi = new MasterDataInput();
            string c;

            c = "v2_character_definition";
            foreach (var x in Docs(c)) mi.CharacterDefinitions.Add(new CharacterDefinition(I32(x, "_id", c), Str(x, "name", c), (EntityType)I32(x, "entity_type", c), I32(x, "base_hp", c), I32(x, "base_mp", c), I32(x, "base_attack", c), I32(x, "base_defense", c)));
            c = "v2_item_definition";
            foreach (var x in Docs(c)) mi.ItemDefinitions.Add(new ItemDefinition(I32(x, "_id", c), Str(x, "name", c), (ItemType)I32(x, "item_type", c), (ItemRarity)I32(x, "rarity", c), I32(x, "price", c), I32(x, "required_level", c), I32(x, "base_attack", c), I32(x, "base_defense", c)));
            c = "v2_zone_definition";
            foreach (var x in Docs(c)) mi.ZoneDefinitions.Add(new ZoneDefinition(I32(x, "_id", c), Str(x, "name", c), (ZoneType)I32(x, "zone_type", c), I32(x, "recommended_level", c)));
            c = "v2_item_tag";
            foreach (var x in Docs(c)) { int a = I32(x, "item_id", c), b = I32(x, "tag_id", c); CheckCompositeId(x, c, a, b); mi.ItemTags.Add(new ItemTag(a, (ItemTagId)b)); }
            c = "v2_status_definition";
            foreach (var x in Docs(c)) mi.StatusDefinitions.Add(new StatusDefinition(I32(x, "_id", c), (StatusType)I32(x, "status_type", c), I32(x, "max_stacks", c), I32(x, "default_duration", c)));
            c = "v2_effect_definition";
            foreach (var x in Docs(c)) mi.EffectDefinitions.Add(new EffectDefinition(I32(x, "_id", c), (EffectType)I32(x, "effect_type", c), I32(x, "value", c)));
            c = "v2_item_effect_link";
            foreach (var x in Docs(c)) { int a = I32(x, "item_id", c), b = I32(x, "effect_id", c); CheckCompositeId(x, c, a, b); mi.ItemEffectLinks.Add(new ItemEffectLink(a, b)); }
            c = "v2_skill_definition";
            foreach (var x in Docs(c)) mi.SkillDefinitions.Add(new SkillDefinition(I32(x, "_id", c), Str(x, "name", c), I32(x, "mp_cost", c), I32(x, "cooldown", c), (TargetType)I32(x, "target_type", c)));
            c = "v2_skill_effect_link";
            foreach (var x in Docs(c)) { int a = I32(x, "skill_id", c), b = I32(x, "effect_id", c); CheckCompositeId(x, c, a, b); mi.SkillEffectLinks.Add(new SkillEffectLink(a, b)); }
            c = "v2_quest_definition";
            foreach (var x in Docs(c)) mi.QuestDefinitions.Add(new QuestDefinition(I32(x, "_id", c), Str(x, "name", c), (QuestType)I32(x, "quest_type", c), I32(x, "required_progress", c)));
            c = "v2_quest_reward";
            foreach (var x in Docs(c)) { int a = I32(x, "quest_id", c), b = I32(x, "item_id", c); CheckCompositeId(x, c, a, b); mi.QuestRewards.Add(new QuestReward(a, b, I32(x, "quantity", c))); }
            c = "v2_loot_table_entry";
            foreach (var x in Docs(c)) { int a = I32(x, "loot_table_id", c), b = I32(x, "item_id", c); CheckCompositeId(x, c, a, b); mi.LootTableEntries.Add(new LootTableEntry(a, b, I32(x, "weight", c))); }

            c = WorldCollection;
            var worldDocs = Docs(c);
            if (worldDocs.Count != 1) throw new FormatException($"{c}: {worldDocs.Count}건 (1건이어야 함)");
            var wd = worldDocs[0];
            if (I32(wd, "_id", c) != 1) throw new FormatException($"{c}._id ≠ 1");
            var rt = new RuntimeData(new WorldState(I64(wd, "current_tick", c), I32(wd, "current_turn", c),
                BinaryPrimitives.ReadUInt64LittleEndian(Bin8(wd, "random_state", c)),
                I32(wd, "next_entity_id", c), I32(wd, "next_inventory_instance_id", c), I32(wd, "next_status_instance_id", c)));

            c = EntitiesCollection;
            foreach (var e in Docs(c))
            {
                int id = I32(e, "_id", c);
                string ctx = $"{c}[{id}]";
                var stats = Doc(e, "stats", ctx);
                string sc = ctx + ".stats";
                rt.Entities.Add(new EntityState(id, I32(e, "definition_id", ctx), (EntityType)I32(e, "entity_type", ctx), I32(e, "level", ctx),
                    I32(stats, "current_hp", sc), I32(stats, "max_hp", sc), I32(stats, "current_mp", sc), I32(stats, "max_mp", sc),
                    I32(stats, "attack", sc), I32(stats, "defense", sc), Bool(stats, "is_alive", sc)));

                var tv = Req(e, "transform", ctx);
                if (tv.Type == BsonType.Document)
                {
                    var t = tv.AsDocument;
                    string tc = ctx + ".transform";
                    rt.Transforms.Add(new TransformState(id, I32(t, "zone_id", tc), Flt(t, "pos_x", tc), Flt(t, "pos_y", tc), Flt(t, "pos_z", tc)));
                }
                else if (tv.Type != BsonType.Null) throw new FormatException($"{ctx}.transform: Document/Null이 아님 ({tv.Type})");

                foreach (var x in Items(e, "inventory", ctx, out var ic)) rt.Inventory.Add(new InventoryEntry(I32(x, "instance_id", ic), id, I32(x, "item_id", ic), I32(x, "quantity", ic), I32(x, "durability", ic)));
                foreach (var x in Items(e, "equipment", ctx, out var ec)) rt.Equipment.Add(new EquipmentState(id, (SlotType)I32(x, "slot_type", ec), I32(x, "instance_id", ec)));
                foreach (var x in Items(e, "statuses", ctx, out var stc)) rt.Statuses.Add(new StatusInstance(I32(x, "instance_id", stc), id, I32(x, "status_id", stc), I32(x, "stacks", stc), I32(x, "remaining_ticks", stc)));
                foreach (var x in Items(e, "skills", ctx, out var skc)) rt.Skills.Add(new SkillState(id, I32(x, "skill_id", skc), I32(x, "remaining_cooldown", skc)));
                foreach (var x in Items(e, "quests", ctx, out var qc)) rt.Quests.Add(new QuestState(id, I32(x, "quest_id", qc), I32(x, "progress", qc), (QuestProgressState)I32(x, "state", qc)));
                foreach (var x in Items(e, "relations", ctx, out var rc)) rt.Relations.Add(new EntityRelation(id, I32(x, "target_id", rc), (RelationType)I32(x, "relation_type", rc)));
                foreach (var x in Items(e, "party_memberships", ctx, out var pc)) rt.PartyMembers.Add(new PartyMember(I32(x, "party_id", pc), id, (PartyRole)I32(x, "role", pc)));
                foreach (var x in Items(e, "attributes", ctx, out var ac))
                    rt.Attributes.Add(new EntityAttribute(id, I32(x, "attribute_id", ac), (AttributeValueType)I32(x, "value_type", ac),
                        I64(x, "int_value", ac), Dbl(x, "real_value", ac), StrOrNull(x, "text_value", ac)));
            }

            return new CanonicalDataSet(complexity, new MasterData(mi), rt);
        }

        static void CheckCompositeId(BsonDocument x, string c, params int[] parts)
        {
            var id = Str(x, "_id", c);
            string expected;
            try { expected = CompositeId(parts); }
            catch (InvalidOperationException ex) { throw new FormatException($"{c}: {ex.Message}"); }
            if (id != expected) throw new FormatException($"{c}._id '{id}' ≠ 키 필드로 계산한 '{expected}'");
        }

        // ---------------- 엄격한 BSON 접근자 ----------------

        static BsonValue Req(BsonDocument d, string key, string ctx)
        {
            if (!d.TryGetValue(key, out var v) || v == null) throw new FormatException($"{ctx}.{key}: 필드 없음");
            return v;
        }

        static BsonValue Typed(BsonDocument d, string key, string ctx, BsonType type)
        {
            var v = Req(d, key, ctx);
            if (v.Type != type) throw new FormatException($"{ctx}.{key}: {type}이 아님 ({v.Type})");
            return v;
        }

        static int I32(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.Int32).AsInt32;
        static long I64(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.Int64).AsInt64;
        static double Dbl(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.Double).AsDouble;
        static bool Bool(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.Boolean).AsBoolean;
        static string Str(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.String).AsString;
        static BsonDocument Doc(BsonDocument d, string key, string ctx) => Typed(d, key, ctx, BsonType.Document).AsDocument;

        static string StrOrNull(BsonDocument d, string key, string ctx)
        {
            var v = Req(d, key, ctx);
            if (v.Type == BsonType.Null) return null;
            if (v.Type != BsonType.String) throw new FormatException($"{ctx}.{key}: String/Null이 아님 ({v.Type})");
            return v.AsString;
        }

        static float Flt(BsonDocument d, string key, string ctx)
        {
            double v = Dbl(d, key, ctx);
            float f = (float)v;
            if (!double.IsFinite(v) || (double)f != v) throw new FormatException($"{ctx}.{key}: float로 손실 없이 복원할 수 없음 ({v:R})");
            return f;
        }

        static byte[] Bin8(BsonDocument d, string key, string ctx)
        {
            var bytes = Typed(d, key, ctx, BsonType.Binary).AsBinary;
            if (bytes.Length != 8) throw new FormatException($"{ctx}.{key}: Binary 길이 {bytes.Length} (8이어야 함)");
            return bytes;
        }

        static IEnumerable<BsonDocument> Items(BsonDocument d, string key, string ctx, out string itemCtx)
        {
            var arr = Typed(d, key, ctx, BsonType.Array).AsArray;
            var list = new List<BsonDocument>(arr.Count);
            for (int i = 0; i < arr.Count; i++)
            {
                if (arr[i] == null || arr[i].Type != BsonType.Document) throw new FormatException($"{ctx}.{key}[{i}]: Document가 아님");
                list.Add(arr[i].AsDocument);
            }
            itemCtx = $"{ctx}.{key}[]";
            return list;
        }
    }
}
