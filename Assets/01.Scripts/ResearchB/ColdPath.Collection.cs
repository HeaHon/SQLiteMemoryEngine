using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>Collection 기준군의 Cold 구현: 모델별 Dictionary 전체를 실제 상태로 쓰고, 변경은 복구 클로저 저널로 되돌린다.</summary>
    public sealed partial class CollectionSession
    {
        WorldState world;
        Dictionary<int, CharacterDefinition> chars;
        Dictionary<int, StatusDefinition> statusDefs;
        Dictionary<int, QuestDefinition> questDefs;
        HashSet<int> zoneIds;
        ILookup<int, QuestReward> rewardsByQuest;
        Dictionary<(int, int), QuestState> quests;
        List<EntityRelation> relations;
        List<PartyMember> party;
        Dictionary<(int, int), EntityAttribute> attributes;
        List<Action> journal;

        void InitCold()
        {
            world = runtime.World;
            chars = master.CharacterDefinitions.ToDictionary(x => x.DefinitionId);
            statusDefs = master.StatusDefinitions.ToDictionary(x => x.StatusId);
            questDefs = master.QuestDefinitions.ToDictionary(x => x.QuestId);
            zoneIds = new HashSet<int>(master.ZoneDefinitions.Select(z => z.ZoneId));
            rewardsByQuest = master.QuestRewards.ToLookup(x => x.QuestId);
            quests = runtime.Quests.ToDictionary(x => (x.EntityId, x.QuestId));
            relations = runtime.Relations.ToList();
            party = runtime.PartyMembers.ToList();
            attributes = runtime.Attributes.ToDictionary(x => (x.EntityId, x.AttributeId));
        }

        void U(Action undo) { if (journal != null) journal.Add(undo); }

        // ---- 트랜잭션 ----
        void IColdStore.BeginUnit() { journal = new List<Action>(64); }
        void IColdStore.CommitUnit() { journal = null; }
        void IColdStore.RollbackUnit()
        {
            var j = journal; journal = null;
            if (j == null) return;
            for (int i = j.Count - 1; i >= 0; i--) j[i]();
        }

        // ---- Master ----
        bool IColdStore.TryItem(int itemId, out int itemType)
        {
            if (items.TryGetValue(itemId, out var d)) { itemType = (int)d.ItemType; return true; }
            itemType = 0; return false;
        }

        bool IColdStore.TryCharacter(int definitionId, out int entityType, out int hp, out int mp, out int atk, out int def)
        {
            if (!chars.TryGetValue(definitionId, out var d)) { entityType = hp = mp = atk = def = 0; return false; }
            entityType = (int)d.EntityType; hp = d.BaseHp; mp = d.BaseMp; atk = d.BaseAttack; def = d.BaseDefense;
            return true;
        }

        bool IColdStore.TryStatusMax(int statusId, out int maxStacks)
        {
            if (statusDefs.TryGetValue(statusId, out var d)) { maxStacks = d.MaxStacks; return true; }
            maxStacks = 0; return false;
        }

        bool IColdStore.TryQuest(int questId, out int required)
        {
            if (questDefs.TryGetValue(questId, out var d)) { required = d.RequiredProgress; return true; }
            required = 0; return false;
        }

        void IColdStore.QuestRewards(int questId, List<int> itemQty)
        {
            foreach (var x in rewardsByQuest[questId].OrderBy(x => x.ItemId)) { itemQty.Add(x.ItemId); itemQty.Add(x.Quantity); }
        }

        bool IColdStore.ZoneExists(int zoneId) => zoneIds.Contains(zoneId);

        // ---- Runtime ----
        bool IColdStore.GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp)
        {
            if (!entities.TryGetValue(entityId, out var e)) { hp = mp = maxHp = maxMp = 0; return false; }
            hp = e.CurrentHp; mp = e.CurrentMp; maxHp = e.MaxHp; maxMp = e.MaxMp;
            return true;
        }

        void IColdStore.SetVitals(int entityId, int hp, int mp, bool alive)
        {
            var e = entities[entityId];
            int oh = e.CurrentHp, om = e.CurrentMp; bool oa = e.IsAlive;
            U(() => { e.CurrentHp = oh; e.CurrentMp = om; e.IsAlive = oa; });
            e.CurrentHp = hp; e.CurrentMp = mp; e.IsAlive = alive;
        }

        void IColdStore.GetWorld(out long tick, out int turn, out int nextEntity, out int nextInventory, out int nextStatus)
        {
            tick = world.CurrentTick; turn = world.CurrentTurn; nextEntity = world.NextEntityId; nextInventory = world.NextInventoryInstanceId; nextStatus = world.NextStatusInstanceId;
        }

        void IColdStore.SetCounters(int nextEntity, int nextInventory, int nextStatus)
        {
            int a = world.NextEntityId, b = world.NextInventoryInstanceId, c = world.NextStatusInstanceId;
            U(() => { world.NextEntityId = a; world.NextInventoryInstanceId = b; world.NextStatusInstanceId = c; });
            world.NextEntityId = nextEntity; world.NextInventoryInstanceId = nextInventory; world.NextStatusInstanceId = nextStatus;
        }

        void IColdStore.AdvanceTick()
        {
            long old = world.CurrentTick;
            U(() => world.CurrentTick = old);
            world.CurrentTick = checked(old + 1);
        }

        bool IColdStore.GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity)
        {
            if (!inventory.TryGetValue(instanceId, out var i)) { ownerId = itemId = quantity = 0; return false; }
            ownerId = i.OwnerId; itemId = i.ItemId; quantity = i.Quantity;
            return true;
        }

        void IColdStore.InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability)
        {
            inventory.Add(instanceId, new InventoryEntry(instanceId, ownerId, itemId, quantity, durability));
            U(() => inventory.Remove(instanceId));
        }

        void IColdStore.SetQuantity(int instanceId, int quantity)
        {
            var i = inventory[instanceId]; int old = i.Quantity;
            U(() => i.Quantity = old);
            i.Quantity = quantity;
        }

        void IColdStore.DeleteInventory(int instanceId)
        {
            var i = inventory[instanceId];
            inventory.Remove(instanceId);
            U(() => inventory[instanceId] = i);
        }

        bool IColdStore.IsEquipped(int instanceId) => equipment.Values.Any(e => e.InstanceId == instanceId);

        int IColdStore.GetEquipment(int entityId, int slot) => equipment.TryGetValue((entityId, (SlotType)slot), out var e) ? e.InstanceId : 0;

        void IColdStore.SetEquipment(int entityId, int slot, int instanceId)
        {
            var key = (entityId, (SlotType)slot);
            equipment.TryGetValue(key, out var old);
            equipment[key] = new EquipmentState(entityId, (SlotType)slot, instanceId);
            U(() => { if (old == null) equipment.Remove(key); else equipment[key] = old; });
        }

        void IColdStore.DeleteEquipment(int entityId, int slot)
        {
            var key = (entityId, (SlotType)slot);
            if (!equipment.TryGetValue(key, out var old)) return;
            equipment.Remove(key);
            U(() => equipment[key] = old);
        }

        int IColdStore.StackSum(int entityId, int statusId) => statuses.Values.Where(s => s.EntityId == entityId && s.StatusId == statusId).Sum(s => s.Stacks);

        void IColdStore.InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining)
        {
            statuses.Add(instanceId, new StatusInstance(instanceId, entityId, statusId, stacks, remaining));
            U(() => statuses.Remove(instanceId));
        }

        bool IColdStore.GetStatusOwner(int instanceId, out int entityId)
        {
            if (statuses.TryGetValue(instanceId, out var s)) { entityId = s.EntityId; return true; }
            entityId = 0; return false;
        }

        void IColdStore.DeleteStatus(int instanceId)
        {
            var s = statuses[instanceId];
            statuses.Remove(instanceId);
            U(() => statuses[instanceId] = s);
        }

        bool IColdStore.GetQuest(int entityId, int questId, out int progress, out int state)
        {
            if (!quests.TryGetValue((entityId, questId), out var q)) { progress = state = 0; return false; }
            progress = q.Progress; state = (int)q.State;
            return true;
        }

        void IColdStore.SetQuest(int entityId, int questId, int progress, int state)
        {
            var q = quests[(entityId, questId)]; int op = q.Progress; var os = q.State;
            U(() => { q.Progress = op; q.State = os; });
            q.Progress = progress; q.State = (QuestProgressState)state;
        }

        void IColdStore.InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z)
        {
            var e = new EntityState(entityId, definitionId, (EntityType)entityType, 1, hp, hp, mp, mp, atk, def, hp > 0);
            var t = new TransformState(entityId, zoneId, x, y, z);
            entities.Add(entityId, e); transforms.Add(entityId, t);
            if (!zones.TryGetValue(zoneId, out var list)) { list = new List<TransformState>(); zones.Add(zoneId, list); }
            list.Add(t);
            U(() => { entities.Remove(entityId); transforms.Remove(entityId); list.Remove(t); });
        }

        bool IColdStore.DeleteEntityCascade(int entityId, int[] removed)
        {
            if (!entities.TryGetValue(entityId, out var e)) return false;
            Array.Clear(removed, 0, removed.Length);
            var inv = inventory.Values.Where(x => x.OwnerId == entityId).ToList();
            var eq = equipment.Values.Where(x => x.EntityId == entityId).ToList();
            var st = statuses.Values.Where(x => x.EntityId == entityId).ToList();
            var sk = skills.Values.Where(x => x.EntityId == entityId).ToList();
            var qs = quests.Values.Where(x => x.EntityId == entityId).ToList();
            var rel = relations.Where(x => x.SourceId == entityId || x.TargetId == entityId).ToList();
            var pm = party.Where(x => x.EntityId == entityId).ToList();
            var at = attributes.Values.Where(x => x.EntityId == entityId).ToList();
            transforms.TryGetValue(entityId, out var tr);
            foreach (var x in eq) { equipment.Remove((x.EntityId, x.SlotType)); }
            foreach (var x in st) statuses.Remove(x.InstanceId);
            foreach (var x in sk) skills.Remove((x.EntityId, x.SkillId));
            foreach (var x in qs) quests.Remove((x.EntityId, x.QuestId));
            foreach (var x in rel) relations.Remove(x);
            foreach (var x in pm) party.Remove(x);
            foreach (var x in at) attributes.Remove((x.EntityId, x.AttributeId));
            foreach (var x in inv) inventory.Remove(x.InstanceId);
            if (tr != null) { transforms.Remove(entityId); zones[tr.ZoneId].Remove(tr); }
            entities.Remove(entityId);
            removed[0] = tr != null ? 1 : 0; removed[1] = inv.Count; removed[2] = eq.Count; removed[3] = st.Count; removed[4] = sk.Count;
            removed[5] = qs.Count; removed[6] = rel.Count; removed[7] = pm.Count; removed[8] = at.Count; removed[9] = 1;
            U(() =>
            {
                entities[entityId] = e;
                if (tr != null) { transforms[entityId] = tr; zones[tr.ZoneId].Add(tr); }
                foreach (var x in inv) inventory[x.InstanceId] = x;
                foreach (var x in eq) equipment[(x.EntityId, x.SlotType)] = x;
                foreach (var x in st) statuses[x.InstanceId] = x;
                foreach (var x in sk) skills[(x.EntityId, x.SkillId)] = x;
                foreach (var x in qs) quests[(x.EntityId, x.QuestId)] = x;
                relations.AddRange(rel); party.AddRange(pm);
                foreach (var x in at) attributes[(x.EntityId, x.AttributeId)] = x;
            });
            return true;
        }

        // ---- 질의 ----
        void IColdStore.FilterInventory(int ownerId, int minRarity, int itemType, HotResult r)
        {
            var rows = inventory.Values.Where(i => i.OwnerId == ownerId)
                .Select(i => (Inv: i, Def: items[i.ItemId]))
                .Where(x => (int)x.Def.Rarity >= minRarity && (itemType == 0 || (int)x.Def.ItemType == itemType))
                .OrderBy(x => x.Inv.InstanceId);
            foreach (var x in rows)
            {
                r.Items.Add(x.Inv.InstanceId); r.Items.Add(x.Inv.ItemId); r.Items.Add(x.Inv.Quantity); r.Items.Add(x.Inv.Durability);
                r.Items.Add((int)x.Def.Rarity); r.Items.Add((int)x.Def.ItemType);
            }
        }

        void IColdStore.SearchItems(int minRarity, int maxLevel, int itemType, HotResult r)
        {
            var rows = items.Values.Where(d => (int)d.Rarity >= minRarity && d.RequiredLevel <= maxLevel && (itemType == 0 || (int)d.ItemType == itemType))
                .OrderBy(d => d.Price).ThenBy(d => d.ItemId);
            foreach (var d in rows)
            {
                r.Items.Add(d.ItemId); r.Items.Add((int)d.Rarity); r.Items.Add(d.RequiredLevel); r.Items.Add(d.Price); r.Names.Add(d.Name);
            }
        }

        void IColdStore.PartyAggregate(int partyId, HotResult r)
        {
            var members = party.Where(p => p.PartyId == partyId).Select(p => entities[p.EntityId]).ToList();
            r.V0 = members.Count; r.V1 = members.Count(m => m.IsAlive);
            ColdOps.Put64(r, members.Sum(m => (long)m.CurrentHp)); ColdOps.Put64(r, members.Sum(m => (long)m.MaxHp));
            ColdOps.Put64(r, members.Sum(m => (long)m.CurrentMp)); ColdOps.Put64(r, members.Sum(m => (long)m.Attack));
            ColdOps.Put64(r, members.Sum(m => (long)m.Defense));
        }

        void IColdStore.WorldAggregate(HotResult r)
        {
            r.V0 = entities.Count; r.V1 = entities.Values.Count(e => e.IsAlive);
            ColdOps.Put64(r, entities.Values.Sum(e => (long)e.CurrentHp)); ColdOps.Put64(r, entities.Values.Sum(e => (long)e.CurrentMp));
            foreach (var g in transforms.Values.GroupBy(t => t.ZoneId).OrderBy(g => g.Key)) { r.Items.Add(g.Key); r.Items.Add(g.Count()); }
        }

        // ---- 내보내기: 모든 Dictionary에서 Canonical을 다시 만든다 ----
        CanonicalDataSet ExportCold()
        {
            var w = new WorldState(world.CurrentTick, world.CurrentTurn, world.RandomState, world.NextEntityId, world.NextInventoryInstanceId, world.NextStatusInstanceId);
            var c = new RuntimeData(w);
            foreach (var x in entities.Values.OrderBy(x => x.EntityId)) c.Entities.Add(new EntityState(x.EntityId, x.DefinitionId, x.EntityType, x.Level, x.CurrentHp, x.MaxHp, x.CurrentMp, x.MaxMp, x.Attack, x.Defense, x.IsAlive));
            foreach (var x in transforms.Values.OrderBy(x => x.EntityId)) c.Transforms.Add(new TransformState(x.EntityId, x.ZoneId, x.PosX, x.PosY, x.PosZ));
            foreach (var x in inventory.Values.OrderBy(x => x.InstanceId)) c.Inventory.Add(new InventoryEntry(x.InstanceId, x.OwnerId, x.ItemId, x.Quantity, x.Durability));
            foreach (var x in equipment.Values.OrderBy(x => x.EntityId).ThenBy(x => x.SlotType)) c.Equipment.Add(new EquipmentState(x.EntityId, x.SlotType, x.InstanceId));
            foreach (var x in statuses.Values.OrderBy(x => x.InstanceId)) c.Statuses.Add(new StatusInstance(x.InstanceId, x.EntityId, x.StatusId, x.Stacks, x.RemainingTicks));
            foreach (var x in skills.Values.OrderBy(x => x.EntityId).ThenBy(x => x.SkillId)) c.Skills.Add(new SkillState(x.EntityId, x.SkillId, x.RemainingCooldown));
            foreach (var x in quests.Values.OrderBy(x => x.EntityId).ThenBy(x => x.QuestId)) c.Quests.Add(new QuestState(x.EntityId, x.QuestId, x.Progress, x.State));
            foreach (var x in relations) c.Relations.Add(new EntityRelation(x.SourceId, x.TargetId, x.RelationType));
            foreach (var x in party) c.PartyMembers.Add(new PartyMember(x.PartyId, x.EntityId, x.Role));
            foreach (var x in attributes.Values.OrderBy(x => x.EntityId).ThenBy(x => x.AttributeId)) c.Attributes.Add(new EntityAttribute(x.EntityId, x.AttributeId, x.ValueType, x.IntValue, x.RealValue, x.TextValue));
            return new CanonicalDataSet(complexity, master, c);
        }
    }
}
