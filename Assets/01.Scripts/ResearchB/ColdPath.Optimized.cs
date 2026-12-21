using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>
    /// Optimized Collection의 Cold 구현: 기존 열 배열(SoA)을 용량 배증으로 늘리고, 삭제는 slot 생존 플래그와 ID → slot / Zone / 소유자 인덱스 제거로 처리한다.
    /// 변경 전 값은 복구 클로저 저널에 남긴다 (틱·단일 Cold 단위에서만 활성).
    /// </summary>
    public sealed partial class OptimizedCollectionSession
    {
        WorldState world;
        int[] invId;
        readonly HashSet<int> equipped = new HashSet<int>();
        Dictionary<int, List<int>> ownerInv;     // 소유자 → InstanceId 오름차순 slot
        Dictionary<int, ItemDefinition> itemDefs;
        ItemDefinition[] itemsByPrice;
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

        static void Grow<T>(ref T[] a, int need)
        {
            if (need > a.Length) Array.Resize(ref a, Math.Max(need, a.Length * 2 + 16));
        }

        void InitCold()
        {
            world = runtime.World;
            invId = new int[invOwner.Length];
            ownerInv = new Dictionary<int, List<int>>();
            for (int i = 0; i < runtime.Inventory.Count; i++)
            {
                var x = runtime.Inventory[i];
                invId[i] = x.InstanceId;
                if (!ownerInv.TryGetValue(x.OwnerId, out var l)) ownerInv.Add(x.OwnerId, l = new List<int>());
                l.Add(i);
            }
            foreach (var l in ownerInv.Values) l.Sort((a, b) => invId[a].CompareTo(invId[b]));
            itemDefs = master.ItemDefinitions.ToDictionary(x => x.ItemId);
            itemsByPrice = master.ItemDefinitions.OrderBy(x => x.Price).ThenBy(x => x.ItemId).ToArray();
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

        void IColdStore.BeginUnit() { journal = new List<Action>(64); }
        void IColdStore.CommitUnit() { journal = null; }
        void IColdStore.RollbackUnit()
        {
            var j = journal; journal = null;
            if (j == null) return;
            for (int i = j.Count - 1; i >= 0; i--) j[i]();
        }

        bool IColdStore.TryItem(int itemId, out int itemType)
        {
            if (itemDefs.TryGetValue(itemId, out var d)) { itemType = (int)d.ItemType; return true; }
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

        bool IColdStore.GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) { hp = mp = maxHp = maxMp = 0; return false; }
            hp = eHp[s]; mp = eMp[s]; maxHp = eMaxHp[s]; maxMp = eMaxMp[s];
            return true;
        }

        void IColdStore.SetVitals(int entityId, int hp, int mp, bool alive)
        {
            int s = entitySlot[entityId];
            int oh = eHp[s], om = eMp[s]; bool oa = eAlive[s];
            U(() => { eHp[s] = oh; eMp[s] = om; eAlive[s] = oa; });
            eHp[s] = hp; eMp[s] = mp; eAlive[s] = alive;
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
            if (!invSlot.TryGetValue(instanceId, out int s)) { ownerId = itemId = quantity = 0; return false; }
            ownerId = invOwner[s]; itemId = invItem[s]; quantity = invQty[s];
            return true;
        }

        void AddInvSlot(int s, int instanceId, int ownerId)
        {
            invSlot[instanceId] = s; invLive[s] = true;
            if (!ownerInv.TryGetValue(ownerId, out var l)) ownerInv.Add(ownerId, l = new List<int>());
            int at = l.BinarySearch(s, Comparer<int>.Create((a, b) => invId[a].CompareTo(invId[b])));
            l.Insert(at < 0 ? ~at : at, s);
        }

        void RemoveInvSlot(int s)
        {
            invSlot.Remove(invId[s]); invLive[s] = false;
            ownerInv[invOwner[s]].Remove(s);
        }

        void IColdStore.InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability)
        {
            int s = nInv++;
            Grow(ref invOwner, nInv); Grow(ref invItem, nInv); Grow(ref invDur, nInv); Grow(ref invQty, nInv); Grow(ref invLive, nInv); Grow(ref invId, nInv);
            invId[s] = instanceId; invOwner[s] = ownerId; invItem[s] = itemId; invQty[s] = quantity; invDur[s] = durability;
            AddInvSlot(s, instanceId, ownerId);
            U(() => { RemoveInvSlot(s); nInv--; });
        }

        void IColdStore.SetQuantity(int instanceId, int quantity)
        {
            int s = invSlot[instanceId], old = invQty[s];
            U(() => invQty[s] = old);
            invQty[s] = quantity;
        }

        void IColdStore.DeleteInventory(int instanceId)
        {
            int s = invSlot[instanceId];
            RemoveInvSlot(s);
            U(() => AddInvSlot(s, instanceId, invOwner[s]));
        }

        bool IColdStore.IsEquipped(int instanceId) => equipped.Contains(instanceId);

        int IColdStore.GetEquipment(int entityId, int slot)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return 0;
            return slot == (int)SlotType.MainHand ? eMainHand[s] : eBody[s];
        }

        void IColdStore.SetEquipment(int entityId, int slot, int instanceId)
        {
            int s = entitySlot[entityId];
            int[] column = slot == (int)SlotType.MainHand ? eMainHand : eBody;
            int old = column[s];
            if (old != 0) equipped.Remove(old);
            column[s] = instanceId; equipped.Add(instanceId);
            U(() => { equipped.Remove(instanceId); column[s] = old; if (old != 0) equipped.Add(old); });
        }

        void IColdStore.DeleteEquipment(int entityId, int slot)
        {
            int s = entitySlot[entityId];
            int[] column = slot == (int)SlotType.MainHand ? eMainHand : eBody;
            int old = column[s];
            if (old == 0) return;
            column[s] = 0; equipped.Remove(old);
            U(() => { column[s] = old; equipped.Add(old); });
        }

        int IColdStore.StackSum(int entityId, int statusId)
        {
            int sum = 0;
            for (int i = 0; i < nSt; i++) if (sLive[i] && sEntity[i] == entityId && sStatus[i] == statusId) sum += sStacks[i];
            return sum;
        }

        void IColdStore.InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining)
        {
            int s = nSt++;
            Grow(ref sEntity, nSt); Grow(ref sRemain, nSt); Grow(ref sStatus, nSt); Grow(ref sStacks, nSt); Grow(ref sLive, nSt);
            sEntity[s] = entityId; sRemain[s] = remaining; sStatus[s] = statusId; sStacks[s] = stacks; sLive[s] = true;
            statusSlot[instanceId] = s;
            U(() => { statusSlot.Remove(instanceId); sLive[s] = false; nSt--; });
        }

        bool IColdStore.GetStatusOwner(int instanceId, out int entityId)
        {
            if (statusSlot.TryGetValue(instanceId, out int s)) { entityId = sEntity[s]; return true; }
            entityId = 0; return false;
        }

        void IColdStore.DeleteStatus(int instanceId)
        {
            int s = statusSlot[instanceId], rem = sRemain[s];
            statusSlot.Remove(instanceId); sLive[s] = false;
            U(() => { sLive[s] = true; sRemain[s] = rem; statusSlot[instanceId] = s; });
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
            int s = nE++;
            Grow(ref eId, nE); Grow(ref eLevel, nE); Grow(ref eHp, nE); Grow(ref eMaxHp, nE); Grow(ref eMp, nE); Grow(ref eMaxMp, nE); Grow(ref eAtk, nE); Grow(ref eDef, nE);
            Grow(ref eMainHand, nE); Grow(ref eBody, nE); Grow(ref eDefinition, nE); Grow(ref eType, nE); Grow(ref tZone, nE);
            Grow(ref eAlive, nE); Grow(ref tHas, nE); Grow(ref eLive, nE); Grow(ref tX, nE); Grow(ref tY, nE); Grow(ref tZ, nE);
            eId[s] = entityId; eLevel[s] = 1; eHp[s] = eMaxHp[s] = hp; eMp[s] = eMaxMp[s] = mp; eAtk[s] = atk; eDef[s] = def;
            eMainHand[s] = 0; eBody[s] = 0; eDefinition[s] = definitionId; eType[s] = entityType; eAlive[s] = hp > 0; eLive[s] = true;
            tHas[s] = true; tX[s] = x; tY[s] = y; tZ[s] = z; tZone[s] = zoneId;
            entitySlot.Add(entityId, s);
            if (!zoneSlots.TryGetValue(zoneId, out var list)) zoneSlots.Add(zoneId, list = new List<int>());
            list.Add(s); // 새 EntityId는 항상 현존 최댓값보다 크다
            U(() => { entitySlot.Remove(entityId); list.Remove(s); eLive[s] = false; tHas[s] = false; nE--; });
        }

        bool IColdStore.DeleteEntityCascade(int entityId, int[] removed)
        {
            if (!entitySlot.TryGetValue(entityId, out int s)) return false;
            Array.Clear(removed, 0, removed.Length);
            var undo = new List<Action>(16);

            // 장비
            int eq = 0;
            int main = eMainHand[s], body = eBody[s];
            if (main != 0) { equipped.Remove(main); eq++; }
            if (body != 0) { equipped.Remove(body); eq++; }
            undo.Add(() => { eMainHand[s] = main; eBody[s] = body; if (main != 0) equipped.Add(main); if (body != 0) equipped.Add(body); });
            // 상태이상
            var st = new List<int>();
            for (int i = 0; i < nSt; i++) if (sLive[i] && sEntity[i] == entityId) st.Add(i);
            foreach (int i in st) { sLive[i] = false; }
            var stIds = new Dictionary<int, int>(); // slot → InstanceId (복구용)
            foreach (var kv in statusSlot.Where(kv => st.Contains(kv.Value)).ToList()) { stIds.Add(kv.Value, kv.Key); statusSlot.Remove(kv.Key); }
            undo.Add(() => { foreach (var kv in stIds) { sLive[kv.Key] = true; statusSlot[kv.Value] = kv.Key; } });
            // 스킬
            var sk = new List<int>();
            for (int i = 0; i < kLive.Length; i++) if (kLive[i] && kEntity[i] == entityId) sk.Add(i);
            foreach (int i in sk) { kLive[i] = false; skillSlot.Remove(SkillKey(entityId, kSkill[i])); }
            undo.Add(() => { foreach (int i in sk) { kLive[i] = true; skillSlot[SkillKey(entityId, kSkill[i])] = i; } });
            // 퀘스트·관계·파티·속성
            var qs = quests.Values.Where(x => x.EntityId == entityId).ToList();
            foreach (var x in qs) quests.Remove((x.EntityId, x.QuestId));
            var rel = relations.Where(x => x.SourceId == entityId || x.TargetId == entityId).ToList();
            foreach (var x in rel) relations.Remove(x);
            var pm = party.Where(x => x.EntityId == entityId).ToList();
            foreach (var x in pm) party.Remove(x);
            var at = attributes.Values.Where(x => x.EntityId == entityId).ToList();
            foreach (var x in at) attributes.Remove((x.EntityId, x.AttributeId));
            undo.Add(() =>
            {
                foreach (var x in qs) quests[(x.EntityId, x.QuestId)] = x;
                relations.AddRange(rel); party.AddRange(pm);
                foreach (var x in at) attributes[(x.EntityId, x.AttributeId)] = x;
            });
            // 인벤토리
            var inv = ownerInv.TryGetValue(entityId, out var il) ? il.ToList() : new List<int>();
            foreach (int i in inv) RemoveInvSlot(i);
            undo.Add(() => { foreach (int i in inv) AddInvSlot(i, invId[i], entityId); });
            // Transform·Entity
            int zone = tZone[s]; bool hadTransform = tHas[s];
            if (zoneSlots.TryGetValue(zone, out var zl)) zl.Remove(s);
            entitySlot.Remove(entityId); eLive[s] = false; tHas[s] = false;
            undo.Add(() =>
            {
                eLive[s] = true; tHas[s] = hadTransform; entitySlot[entityId] = s;
                if (zoneSlots.TryGetValue(zone, out var z2)) { int at2 = z2.BinarySearch(s, Comparer<int>.Create((a, b) => eId[a].CompareTo(eId[b]))); z2.Insert(at2 < 0 ? ~at2 : at2, s); }
            });

            removed[0] = hadTransform ? 1 : 0; removed[1] = inv.Count; removed[2] = eq; removed[3] = st.Count; removed[4] = sk.Count;
            removed[5] = qs.Count; removed[6] = rel.Count; removed[7] = pm.Count; removed[8] = at.Count; removed[9] = 1;
            U(() => { for (int i = undo.Count - 1; i >= 0; i--) undo[i](); });
            return true;
        }

        void IColdStore.FilterInventory(int ownerId, int minRarity, int itemType, HotResult r)
        {
            if (!ownerInv.TryGetValue(ownerId, out var slots)) return;
            for (int i = 0; i < slots.Count; i++)
            {
                int s = slots[i];
                var d = itemDefs[invItem[s]];
                if ((int)d.Rarity < minRarity || (itemType != 0 && (int)d.ItemType != itemType)) continue;
                r.Items.Add(invId[s]); r.Items.Add(invItem[s]); r.Items.Add(invQty[s]); r.Items.Add(invDur[s]); r.Items.Add((int)d.Rarity); r.Items.Add((int)d.ItemType);
            }
        }

        void IColdStore.SearchItems(int minRarity, int maxLevel, int itemType, HotResult r)
        {
            for (int i = 0; i < itemsByPrice.Length; i++)
            {
                var d = itemsByPrice[i];
                if ((int)d.Rarity < minRarity || d.RequiredLevel > maxLevel || (itemType != 0 && (int)d.ItemType != itemType)) continue;
                r.Items.Add(d.ItemId); r.Items.Add((int)d.Rarity); r.Items.Add(d.RequiredLevel); r.Items.Add(d.Price); r.Names.Add(d.Name);
            }
        }

        void IColdStore.PartyAggregate(int partyId, HotResult r)
        {
            long hp = 0, maxHp = 0, mp = 0, atk = 0, def = 0; int count = 0, alive = 0;
            for (int i = 0; i < party.Count; i++)
            {
                if (party[i].PartyId != partyId) continue;
                int s = entitySlot[party[i].EntityId];
                count++; if (eAlive[s]) alive++;
                hp += eHp[s]; maxHp += eMaxHp[s]; mp += eMp[s]; atk += eAtk[s]; def += eDef[s];
            }
            r.V0 = count; r.V1 = alive;
            ColdOps.Put64(r, hp); ColdOps.Put64(r, maxHp); ColdOps.Put64(r, mp); ColdOps.Put64(r, atk); ColdOps.Put64(r, def);
        }

        void IColdStore.WorldAggregate(HotResult r)
        {
            long hp = 0, mp = 0; int count = 0, alive = 0;
            for (int s = 0; s < nE; s++)
            {
                if (!eLive[s]) continue;
                count++; if (eAlive[s]) alive++;
                hp += eHp[s]; mp += eMp[s];
            }
            r.V0 = count; r.V1 = alive;
            ColdOps.Put64(r, hp); ColdOps.Put64(r, mp);
            foreach (var z in zoneSlots.OrderBy(z => z.Key))
            {
                int n = 0;
                for (int i = 0; i < z.Value.Count; i++) if (tHas[z.Value[i]]) n++;
                if (n > 0) { r.Items.Add(z.Key); r.Items.Add(n); }
            }
        }

        CanonicalDataSet ExportCold()
        {
            var w = new WorldState(world.CurrentTick, world.CurrentTurn, world.RandomState, world.NextEntityId, world.NextInventoryInstanceId, world.NextStatusInstanceId);
            var c = new RuntimeData(w);
            var order = new List<int>();
            for (int s = 0; s < nE; s++) if (eLive[s]) order.Add(s);
            order.Sort((a, b) => eId[a].CompareTo(eId[b]));
            foreach (int s in order)
            {
                c.Entities.Add(new EntityState(eId[s], eDefinition[s], (EntityType)eType[s], eLevel[s], eHp[s], eMaxHp[s], eMp[s], eMaxMp[s], eAtk[s], eDef[s], eAlive[s]));
                if (tHas[s]) c.Transforms.Add(new TransformState(eId[s], tZone[s], tX[s], tY[s], tZ[s]));
                if (eMainHand[s] != 0) c.Equipment.Add(new EquipmentState(eId[s], SlotType.MainHand, eMainHand[s]));
                if (eBody[s] != 0) c.Equipment.Add(new EquipmentState(eId[s], SlotType.Body, eBody[s]));
            }
            foreach (var kv in invSlot.OrderBy(k => k.Key)) c.Inventory.Add(new InventoryEntry(kv.Key, invOwner[kv.Value], invItem[kv.Value], invQty[kv.Value], invDur[kv.Value]));
            foreach (var kv in statusSlot.OrderBy(k => k.Key)) c.Statuses.Add(new StatusInstance(kv.Key, sEntity[kv.Value], sStatus[kv.Value], sStacks[kv.Value], sRemain[kv.Value]));
            foreach (var kv in skillSlot.OrderBy(k => k.Key)) c.Skills.Add(new SkillState(kEntity[kv.Value], kSkill[kv.Value], kCd[kv.Value]));
            foreach (var x in quests.Values.OrderBy(x => x.EntityId).ThenBy(x => x.QuestId)) c.Quests.Add(new QuestState(x.EntityId, x.QuestId, x.Progress, x.State));
            foreach (var x in relations) c.Relations.Add(new EntityRelation(x.SourceId, x.TargetId, x.RelationType));
            foreach (var x in party) c.PartyMembers.Add(new PartyMember(x.PartyId, x.EntityId, x.Role));
            foreach (var x in attributes.Values.OrderBy(x => x.EntityId).ThenBy(x => x.AttributeId)) c.Attributes.Add(new EntityAttribute(x.EntityId, x.AttributeId, x.ValueType, x.IntValue, x.RealValue, x.TextValue));
            return new CanonicalDataSet(complexity, master, c);
        }
    }
}
