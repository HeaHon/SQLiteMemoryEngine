using System;
using System.Collections.Generic;
using System.Linq;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>LiteDB Cold 공통: 트랜잭션, Master 조회, WorldState, 아이템 검색. 변경은 실제 BSON 컬렉션에서만 일어난다.</summary>
    public abstract partial class LiteDbSessionBase
    {
        readonly Dictionary<string, ILiteCollection<BsonDocument>> collections = new Dictionary<string, ILiteCollection<BsonDocument>>();

        protected ILiteCollection<BsonDocument> Col(string name)
        {
            if (!collections.TryGetValue(name, out var c)) collections.Add(name, c = Db.GetCollection(name));
            return c;
        }

        public void BeginUnit() { if (!Db.BeginTrans()) throw new InvalidOperationException("LiteDB 트랜잭션 시작 실패"); }
        public void CommitUnit() { if (!Db.Commit()) throw new InvalidOperationException("LiteDB 커밋 실패"); }
        public void RollbackUnit() { Db.Rollback(); }

        public bool TryItem(int itemId, out int itemType)
        {
            var d = Items.FindById(itemId);
            itemType = d == null ? 0 : d["item_type"].AsInt32; return d != null;
        }

        public bool TryCharacter(int definitionId, out int entityType, out int hp, out int mp, out int atk, out int def)
        {
            var d = Col("v2_character_definition").FindById(definitionId);
            if (d == null) { entityType = hp = mp = atk = def = 0; return false; }
            entityType = d["entity_type"].AsInt32; hp = d["base_hp"].AsInt32; mp = d["base_mp"].AsInt32; atk = d["base_attack"].AsInt32; def = d["base_defense"].AsInt32;
            return true;
        }

        public bool TryStatusMax(int statusId, out int maxStacks)
        {
            var d = Col("v2_status_definition").FindById(statusId);
            maxStacks = d == null ? 0 : d["max_stacks"].AsInt32; return d != null;
        }

        public bool TryQuest(int questId, out int required)
        {
            var d = Col("v2_quest_definition").FindById(questId);
            required = d == null ? 0 : d["required_progress"].AsInt32; return d != null;
        }

        public void QuestRewards(int questId, List<int> itemQty)
        {
            foreach (var d in Col("v2_quest_reward").Find(Query.Between("_id", DocumentMapper.CompositeId(questId, 1), DocumentMapper.CompositeId(questId, int.MaxValue))))
            { itemQty.Add(d["item_id"].AsInt32); itemQty.Add(d["quantity"].AsInt32); }
        }

        public bool ZoneExists(int zoneId) => Col("v2_zone_definition").FindById(zoneId) != null;

        BsonDocument WorldDoc() => Col(DocumentMapper.WorldCollection).FindById(1);

        public void GetWorld(out long tick, out int turn, out int nextEntity, out int nextInventory, out int nextStatus)
        {
            var w = WorldDoc();
            tick = w["current_tick"].AsInt64; turn = w["current_turn"].AsInt32; nextEntity = w["next_entity_id"].AsInt32; nextInventory = w["next_inventory_instance_id"].AsInt32; nextStatus = w["next_status_instance_id"].AsInt32;
        }

        public void SetCounters(int nextEntity, int nextInventory, int nextStatus)
        {
            var w = WorldDoc();
            w["next_entity_id"] = nextEntity; w["next_inventory_instance_id"] = nextInventory; w["next_status_instance_id"] = nextStatus;
            if (!Col(DocumentMapper.WorldCollection).Update(w)) throw new InvalidOperationException("WorldState 갱신 실패");
        }

        public void AdvanceTick()
        {
            var w = WorldDoc();
            w["current_tick"] = new BsonValue(checked(w["current_tick"].AsInt64 + 1));
            if (!Col(DocumentMapper.WorldCollection).Update(w)) throw new InvalidOperationException("CurrentTick 갱신 실패");
        }

        public void SearchItems(int minRarity, int maxLevel, int itemType, HotResult r)
        {
            var rows = Items.Find(Query.And(Query.GTE("rarity", minRarity), Query.LTE("required_level", maxLevel)))
                .Where(d => itemType == 0 || d["item_type"].AsInt32 == itemType)
                .OrderBy(d => d["price"].AsInt32).ThenBy(d => d["_id"].AsInt32);
            foreach (var d in rows)
            {
                r.Items.Add(d["_id"].AsInt32); r.Items.Add(d["rarity"].AsInt32); r.Items.Add(d["required_level"].AsInt32); r.Items.Add(d["price"].AsInt32); r.Names.Add(d["name"].AsString);
            }
        }

        // ---- 모양별 구현 ----
        public abstract bool GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp);
        public abstract void SetVitals(int entityId, int hp, int mp, bool alive);
        public abstract bool GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity);
        public abstract void InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability);
        public abstract void SetQuantity(int instanceId, int quantity);
        public abstract void DeleteInventory(int instanceId);
        public abstract bool IsEquipped(int instanceId);
        public abstract int GetEquipment(int entityId, int slot);
        public abstract void SetEquipment(int entityId, int slot, int instanceId);
        public abstract void DeleteEquipment(int entityId, int slot);
        public abstract int StackSum(int entityId, int statusId);
        public abstract void InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining);
        public abstract bool GetStatusOwner(int instanceId, out int entityId);
        public abstract void DeleteStatus(int instanceId);
        public abstract bool GetQuest(int entityId, int questId, out int progress, out int state);
        public abstract void SetQuest(int entityId, int questId, int progress, int state);
        public abstract void InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z);
        public abstract bool DeleteEntityCascade(int entityId, int[] removed);
        public abstract void FilterInventory(int ownerId, int minRarity, int itemType, HotResult r);
        public abstract void PartyAggregate(int partyId, HotResult r);
        public abstract void WorldAggregate(HotResult r);

        protected static void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException(what + " 실패"); }

        protected void AddInvRow(HotResult r, int inst, int item, int qty, int dur)
        {
            var d = Items.FindById(item);
            r.Items.Add(inst); r.Items.Add(item); r.Items.Add(qty); r.Items.Add(dur); r.Items.Add(d["rarity"].AsInt32); r.Items.Add(d["item_type"].AsInt32);
        }

        protected bool InvPass(int item, int minRarity, int itemType)
        {
            var d = Items.FindById(item);
            return d["rarity"].AsInt32 >= minRarity && (itemType == 0 || d["item_type"].AsInt32 == itemType);
        }

        protected void FinishWorld(HotResult r, int count, int alive, long hp, long mp, SortedDictionary<int, int> zones)
        {
            r.V0 = count; r.V1 = alive; ColdOps.Put64(r, hp); ColdOps.Put64(r, mp);
            foreach (var z in zones) { r.Items.Add(z.Key); r.Items.Add(z.Value); }
        }
    }

    // =====================================================================
    // Relational·Sparse: 평면 컬렉션 (Sparse Entity 문서의 attributes는 Entity 삭제와 함께 제거된다)
    // =====================================================================

    public sealed partial class LiteDbFlatSession
    {
        bool sparse => Shape == "Sparse";
        ILiteCollection<BsonDocument> Quests => Col("v2_quest_state");

        public override bool GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp)
        {
            var e = entities.FindById(entityId);
            if (e == null) { hp = mp = maxHp = maxMp = 0; return false; }
            hp = e["current_hp"].AsInt32; mp = e["current_mp"].AsInt32; maxHp = e["max_hp"].AsInt32; maxMp = e["max_mp"].AsInt32;
            return true;
        }

        public override void SetVitals(int entityId, int hp, int mp, bool alive)
        {
            var e = entities.FindById(entityId);
            e["current_hp"] = hp; e["current_mp"] = mp; e["is_alive"] = alive;
            Check(entities.Update(e), $"Entity {entityId} 갱신");
        }

        public override bool GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity)
        {
            var i = inventory.FindById(instanceId);
            if (i == null) { ownerId = itemId = quantity = 0; return false; }
            ownerId = i["owner_id"].AsInt32; itemId = i["item_id"].AsInt32; quantity = i["quantity"].AsInt32;
            return true;
        }

        public override void InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability) =>
            inventory.Insert(new BsonDocument { ["_id"] = instanceId, ["instance_id"] = instanceId, ["owner_id"] = ownerId, ["item_id"] = itemId, ["quantity"] = quantity, ["durability"] = durability });

        public override void SetQuantity(int instanceId, int quantity)
        {
            var i = inventory.FindById(instanceId); i["quantity"] = quantity;
            Check(inventory.Update(i), $"Inventory {instanceId} 갱신");
        }

        public override void DeleteInventory(int instanceId) => Check(inventory.Delete(instanceId), $"Inventory {instanceId} 삭제");

        public override bool IsEquipped(int instanceId) => equipment.FindOne(Query.EQ("instance_id", instanceId)) != null;

        public override int GetEquipment(int entityId, int slot)
        {
            var d = equipment.FindById(DocumentMapper.CompositeId(entityId, slot));
            return d == null ? 0 : d["instance_id"].AsInt32;
        }

        public override void SetEquipment(int entityId, int slot, int instanceId)
        {
            string id = DocumentMapper.CompositeId(entityId, slot);
            var d = equipment.FindById(id);
            if (d == null) equipment.Insert(new BsonDocument { ["_id"] = id, ["entity_id"] = entityId, ["slot_type"] = slot, ["instance_id"] = instanceId });
            else { d["instance_id"] = instanceId; Check(equipment.Update(d), "Equipment 갱신"); }
        }

        public override void DeleteEquipment(int entityId, int slot) => equipment.Delete(DocumentMapper.CompositeId(entityId, slot));

        public override int StackSum(int entityId, int statusId) =>
            statuses.Find(Query.And(Query.EQ("entity_id", entityId), Query.EQ("status_id", statusId))).Sum(s => s["stacks"].AsInt32);

        public override void InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining) =>
            statuses.Insert(new BsonDocument { ["_id"] = instanceId, ["instance_id"] = instanceId, ["entity_id"] = entityId, ["status_id"] = statusId, ["stacks"] = stacks, ["remaining_ticks"] = remaining });

        public override bool GetStatusOwner(int instanceId, out int entityId)
        {
            var s = statuses.FindById(instanceId);
            entityId = s == null ? 0 : s["entity_id"].AsInt32; return s != null;
        }

        public override void DeleteStatus(int instanceId) => Check(statuses.Delete(instanceId), $"Status {instanceId} 삭제");

        public override bool GetQuest(int entityId, int questId, out int progress, out int state)
        {
            var q = Quests.FindById(DocumentMapper.CompositeId(entityId, questId));
            if (q == null) { progress = state = 0; return false; }
            progress = q["progress"].AsInt32; state = q["state"].AsInt32;
            return true;
        }

        public override void SetQuest(int entityId, int questId, int progress, int state)
        {
            var q = Quests.FindById(DocumentMapper.CompositeId(entityId, questId));
            q["progress"] = progress; q["state"] = state;
            Check(Quests.Update(q), "Quest 갱신");
        }

        public override void InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z)
        {
            var e = new BsonDocument
            {
                ["_id"] = entityId, ["entity_id"] = entityId, ["definition_id"] = definitionId, ["entity_type"] = entityType, ["level"] = 1,
                ["current_hp"] = hp, ["max_hp"] = hp, ["current_mp"] = mp, ["max_mp"] = mp, ["attack"] = atk, ["defense"] = def, ["is_alive"] = hp > 0,
            };
            if (sparse) e["attributes"] = new BsonDocument();
            entities.Insert(e);
            transforms.Insert(new BsonDocument { ["_id"] = entityId, ["entity_id"] = entityId, ["zone_id"] = zoneId, ["pos_x"] = (double)x, ["pos_y"] = (double)y, ["pos_z"] = (double)z });
        }

        public override bool DeleteEntityCascade(int entityId, int[] removed)
        {
            Array.Clear(removed, 0, removed.Length);
            var e = entities.FindById(entityId);
            if (e == null) return false;
            removed[2] = equipment.DeleteMany(Query.EQ("entity_id", entityId));
            removed[3] = statuses.DeleteMany(Query.EQ("entity_id", entityId));
            removed[4] = skills.DeleteMany(Query.EQ("entity_id", entityId));
            removed[5] = Quests.DeleteMany(Query.EQ("entity_id", entityId));
            removed[6] = Col("v2_entity_relation").DeleteMany(Query.Or(Query.EQ("source_id", entityId), Query.EQ("target_id", entityId)));
            removed[7] = Col("v2_party_member").DeleteMany(Query.EQ("entity_id", entityId));
            removed[8] = sparse ? e["attributes"].AsDocument.Count : Col("v2_entity_attribute").DeleteMany(Query.EQ("entity_id", entityId));
            removed[1] = inventory.DeleteMany(Query.EQ("owner_id", entityId));
            removed[0] = transforms.Delete(entityId) ? 1 : 0;
            removed[9] = entities.Delete(entityId) ? 1 : 0;
            return true;
        }

        public override void FilterInventory(int ownerId, int minRarity, int itemType, HotResult r)
        {
            foreach (var i in inventory.Find(Query.EQ("owner_id", ownerId)).OrderBy(i => i["_id"].AsInt32))
                if (InvPass(i["item_id"].AsInt32, minRarity, itemType)) AddInvRow(r, i["_id"].AsInt32, i["item_id"].AsInt32, i["quantity"].AsInt32, i["durability"].AsInt32);
        }

        public override void PartyAggregate(int partyId, HotResult r)
        {
            long hp = 0, maxHp = 0, mp = 0, atk = 0, def = 0; int count = 0, alive = 0;
            foreach (var p in Col("v2_party_member").Find(Query.EQ("party_id", partyId)))
            {
                var e = entities.FindById(p["entity_id"]);
                count++; if (e["is_alive"].AsBoolean) alive++;
                hp += e["current_hp"].AsInt32; maxHp += e["max_hp"].AsInt32; mp += e["current_mp"].AsInt32; atk += e["attack"].AsInt32; def += e["defense"].AsInt32;
            }
            r.V0 = count; r.V1 = alive;
            ColdOps.Put64(r, hp); ColdOps.Put64(r, maxHp); ColdOps.Put64(r, mp); ColdOps.Put64(r, atk); ColdOps.Put64(r, def);
        }

        public override void WorldAggregate(HotResult r)
        {
            long hp = 0, mp = 0; int count = 0, alive = 0;
            foreach (var e in entities.FindAll()) { count++; if (e["is_alive"].AsBoolean) alive++; hp += e["current_hp"].AsInt32; mp += e["current_mp"].AsInt32; }
            var zones = new SortedDictionary<int, int>();
            foreach (var t in transforms.FindAll()) { int z = t["zone_id"].AsInt32; zones[z] = zones.TryGetValue(z, out int n) ? n + 1 : 1; }
            FinishWorld(r, count, alive, hp, mp, zones);
        }
    }

    // =====================================================================
    // Document: v2_entities 문서의 중첩 배열 (Relational로 변환하지 않는다)
    // =====================================================================

    public sealed partial class LiteDbDocumentSession
    {
        BsonDocument Stats(BsonDocument e) => e["stats"].AsDocument;

        /// <summary>배열 항목이 key 필드 == value인 Entity 문서와 인덱스를 찾는다 (전체 문서 스캔).</summary>
        BsonDocument FindIn(string array, string key, int value, out int index)
        {
            foreach (var e in entities.FindAll())
            {
                var a = e[array].AsArray;
                for (int i = 0; i < a.Count; i++)
                    if (a[i].AsDocument[key].AsInt32 == value) { index = i; return e; }
            }
            index = -1; return null;
        }

        static int IndexOfKey(BsonArray a, string key, int value)
        {
            for (int i = 0; i < a.Count; i++) if (a[i].AsDocument[key].AsInt32 == value) return i;
            return -1;
        }

        void Save(BsonDocument e) => Check(entities.Update(e), $"Entity {e["_id"]} 갱신");

        public override bool GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp)
        {
            var e = entities.FindById(entityId);
            if (e == null) { hp = mp = maxHp = maxMp = 0; return false; }
            var s = Stats(e);
            hp = s["current_hp"].AsInt32; mp = s["current_mp"].AsInt32; maxHp = s["max_hp"].AsInt32; maxMp = s["max_mp"].AsInt32;
            return true;
        }

        public override void SetVitals(int entityId, int hp, int mp, bool alive)
        {
            var e = entities.FindById(entityId);
            var s = Stats(e); s["current_hp"] = hp; s["current_mp"] = mp; s["is_alive"] = alive;
            Save(e);
        }

        public override bool GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity)
        {
            var e = FindIn("inventory", "instance_id", instanceId, out int i);
            if (e == null) { ownerId = itemId = quantity = 0; return false; }
            var d = e["inventory"].AsArray[i].AsDocument;
            ownerId = e["_id"].AsInt32; itemId = d["item_id"].AsInt32; quantity = d["quantity"].AsInt32;
            return true;
        }

        public override void InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability)
        {
            var e = entities.FindById(ownerId);
            e["inventory"].AsArray.Add(new BsonDocument { ["instance_id"] = instanceId, ["item_id"] = itemId, ["quantity"] = quantity, ["durability"] = durability });
            Save(e);
        }

        public override void SetQuantity(int instanceId, int quantity)
        {
            var e = FindIn("inventory", "instance_id", instanceId, out int i);
            e["inventory"].AsArray[i].AsDocument["quantity"] = quantity;
            Save(e);
        }

        public override void DeleteInventory(int instanceId)
        {
            var e = FindIn("inventory", "instance_id", instanceId, out int i);
            e["inventory"].AsArray.RemoveAt(i);
            Save(e);
        }

        public override bool IsEquipped(int instanceId) => FindIn("equipment", "instance_id", instanceId, out _) != null;

        public override int GetEquipment(int entityId, int slot)
        {
            var e = entities.FindById(entityId);
            if (e == null) return 0;
            var a = e["equipment"].AsArray; int i = IndexOfKey(a, "slot_type", slot);
            return i < 0 ? 0 : a[i].AsDocument["instance_id"].AsInt32;
        }

        public override void SetEquipment(int entityId, int slot, int instanceId)
        {
            var e = entities.FindById(entityId);
            var a = e["equipment"].AsArray; int i = IndexOfKey(a, "slot_type", slot);
            if (i >= 0) a[i].AsDocument["instance_id"] = instanceId;
            else a.Add(new BsonDocument { ["slot_type"] = slot, ["instance_id"] = instanceId });
            Save(e);
        }

        public override void DeleteEquipment(int entityId, int slot)
        {
            var e = entities.FindById(entityId);
            var a = e["equipment"].AsArray; int i = IndexOfKey(a, "slot_type", slot);
            if (i < 0) return;
            a.RemoveAt(i); Save(e);
        }

        public override int StackSum(int entityId, int statusId)
        {
            var e = entities.FindById(entityId); int sum = 0;
            foreach (var s in e["statuses"].AsArray) if (s.AsDocument["status_id"].AsInt32 == statusId) sum += s.AsDocument["stacks"].AsInt32;
            return sum;
        }

        public override void InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining)
        {
            var e = entities.FindById(entityId);
            e["statuses"].AsArray.Add(new BsonDocument { ["instance_id"] = instanceId, ["status_id"] = statusId, ["stacks"] = stacks, ["remaining_ticks"] = remaining });
            Save(e);
        }

        public override bool GetStatusOwner(int instanceId, out int entityId)
        {
            var e = FindIn("statuses", "instance_id", instanceId, out _);
            entityId = e == null ? 0 : e["_id"].AsInt32; return e != null;
        }

        public override void DeleteStatus(int instanceId)
        {
            var e = FindIn("statuses", "instance_id", instanceId, out int i);
            e["statuses"].AsArray.RemoveAt(i); Save(e);
        }

        public override bool GetQuest(int entityId, int questId, out int progress, out int state)
        {
            var e = entities.FindById(entityId);
            int i = e == null ? -1 : IndexOfKey(e["quests"].AsArray, "quest_id", questId);
            if (i < 0) { progress = state = 0; return false; }
            var q = e["quests"].AsArray[i].AsDocument;
            progress = q["progress"].AsInt32; state = q["state"].AsInt32;
            return true;
        }

        public override void SetQuest(int entityId, int questId, int progress, int state)
        {
            var e = entities.FindById(entityId);
            var q = e["quests"].AsArray[IndexOfKey(e["quests"].AsArray, "quest_id", questId)].AsDocument;
            q["progress"] = progress; q["state"] = state;
            Save(e);
        }

        public override void InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z)
        {
            entities.Insert(new BsonDocument
            {
                ["_id"] = entityId, ["definition_id"] = definitionId, ["entity_type"] = entityType, ["level"] = 1,
                ["stats"] = new BsonDocument { ["current_hp"] = hp, ["max_hp"] = hp, ["current_mp"] = mp, ["max_mp"] = mp, ["attack"] = atk, ["defense"] = def, ["is_alive"] = hp > 0 },
                ["transform"] = new BsonDocument { ["zone_id"] = zoneId, ["pos_x"] = (double)x, ["pos_y"] = (double)y, ["pos_z"] = (double)z },
                ["inventory"] = new BsonArray(), ["equipment"] = new BsonArray(), ["statuses"] = new BsonArray(), ["skills"] = new BsonArray(),
                ["quests"] = new BsonArray(), ["relations"] = new BsonArray(), ["party_memberships"] = new BsonArray(), ["attributes"] = new BsonArray(),
            });
        }

        public override bool DeleteEntityCascade(int entityId, int[] removed)
        {
            Array.Clear(removed, 0, removed.Length);
            var e = entities.FindById(entityId);
            if (e == null) return false;
            int inbound = 0;
            foreach (var other in entities.FindAll().Where(o => o["_id"].AsInt32 != entityId).ToList())
            {
                var rel = other["relations"].AsArray; int before = rel.Count;
                for (int i = rel.Count - 1; i >= 0; i--) if (rel[i].AsDocument["target_id"].AsInt32 == entityId) rel.RemoveAt(i);
                if (rel.Count != before) { inbound += before - rel.Count; Save(other); }
            }
            removed[0] = e["transform"].IsNull ? 0 : 1; removed[1] = e["inventory"].AsArray.Count; removed[2] = e["equipment"].AsArray.Count;
            removed[3] = e["statuses"].AsArray.Count; removed[4] = e["skills"].AsArray.Count; removed[5] = e["quests"].AsArray.Count;
            removed[6] = e["relations"].AsArray.Count + inbound; removed[7] = e["party_memberships"].AsArray.Count; removed[8] = e["attributes"].AsArray.Count;
            removed[9] = entities.Delete(entityId) ? 1 : 0;
            return true;
        }

        public override void FilterInventory(int ownerId, int minRarity, int itemType, HotResult r)
        {
            var e = entities.FindById(ownerId);
            foreach (var d in e["inventory"].AsArray.Select(v => v.AsDocument).OrderBy(d => d["instance_id"].AsInt32))
                if (InvPass(d["item_id"].AsInt32, minRarity, itemType)) AddInvRow(r, d["instance_id"].AsInt32, d["item_id"].AsInt32, d["quantity"].AsInt32, d["durability"].AsInt32);
        }

        public override void PartyAggregate(int partyId, HotResult r)
        {
            long hp = 0, maxHp = 0, mp = 0, atk = 0, def = 0; int count = 0, alive = 0;
            foreach (var e in entities.FindAll())
            {
                if (!e["party_memberships"].AsArray.Any(p => p.AsDocument["party_id"].AsInt32 == partyId)) continue;
                var s = Stats(e);
                count++; if (s["is_alive"].AsBoolean) alive++;
                hp += s["current_hp"].AsInt32; maxHp += s["max_hp"].AsInt32; mp += s["current_mp"].AsInt32; atk += s["attack"].AsInt32; def += s["defense"].AsInt32;
            }
            r.V0 = count; r.V1 = alive;
            ColdOps.Put64(r, hp); ColdOps.Put64(r, maxHp); ColdOps.Put64(r, mp); ColdOps.Put64(r, atk); ColdOps.Put64(r, def);
        }

        public override void WorldAggregate(HotResult r)
        {
            long hp = 0, mp = 0; int count = 0, alive = 0;
            var zones = new SortedDictionary<int, int>();
            foreach (var e in entities.FindAll())
            {
                var s = Stats(e);
                count++; if (s["is_alive"].AsBoolean) alive++;
                hp += s["current_hp"].AsInt32; mp += s["current_mp"].AsInt32;
                if (!e["transform"].IsNull) { int z = e["transform"].AsDocument["zone_id"].AsInt32; zones[z] = zones.TryGetValue(z, out int n) ? n + 1 : 1; }
            }
            FinishWorld(r, count, alive, hp, mp, zones);
        }
    }
}
