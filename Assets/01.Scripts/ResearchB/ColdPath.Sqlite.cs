using System;
using System.Collections.Generic;
using System.Globalization;
using SQLite;
using SQLitePCL;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>Cold 질의 결과 행. 열 별칭 A..H는 정수, S는 문자열, R은 실수다 (ORM과 Native가 같은 별칭을 쓴다).</summary>
    public sealed class ColdRow
    {
        public long? A { get; set; } public long? B { get; set; } public long? C { get; set; } public long? D { get; set; }
        public long? E { get; set; } public long? F { get; set; } public long? G { get; set; } public long? H { get; set; }
        public string S { get; set; }
        public double? R { get; set; }
        public int I(char column) { long? v = column == 'A' ? A : column == 'B' ? B : column == 'C' ? C : column == 'D' ? D : column == 'E' ? E : column == 'F' ? F : column == 'G' ? G : H; return checked((int)(v ?? 0)); }
    }

    sealed partial class NativeStatement
    {
        public void Long(int index, long value) => Check2(raw.sqlite3_bind_int64(stmt, index, value), "bind int64");
        public void Blob(int index, byte[] value) => Check2(raw.sqlite3_bind_blob(stmt, index, value), "bind blob");
        public void Text(int index, string value) => Check2(raw.sqlite3_bind_text(stmt, index, value), "bind text");
        public int ColumnCount => raw.sqlite3_column_count(stmt);
        public string ColumnName(int i) => raw.sqlite3_column_name(stmt, i).utf8_to_string();
        public long ColLong(int i) => raw.sqlite3_column_int64(stmt, i);
        public double ColReal(int i) => raw.sqlite3_column_double(stmt, i);
        public string ColText(int i) => raw.sqlite3_column_text(stmt, i).utf8_to_string();
        public bool ColNull(int i) => raw.sqlite3_column_type(stmt, i) == raw.SQLITE_NULL;
        void Check2(int rc, string what)
        {
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"{what} 실패 (rc={rc}): {raw.sqlite3_errmsg(db).utf8_to_string()}");
        }
    }

    public sealed partial class SqliteNativeSession
    {
        readonly Dictionary<string, NativeStatement> coldCache = new Dictionary<string, NativeStatement>(StringComparer.Ordinal);
        public int ColdPreparedStatementCount => coldCache.Count;

        NativeStatement ColdStatement(string sql)
        {
            if (!coldCache.TryGetValue(sql, out var s)) { s = new NativeStatement(Db.Handle, sql); coldCache.Add(sql, s); }
            return s;
        }

        static void BindAll(NativeStatement s, object[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case int v: s.Int(i + 1, v); break;
                    case long v: s.Long(i + 1, v); break;
                    case bool v: s.Int(i + 1, v ? 1 : 0); break;
                    case float v: s.Real(i + 1, v); break;
                    case double v: s.Real(i + 1, v); break;
                    case string v: s.Text(i + 1, v); break;
                    case byte[] v: s.Blob(i + 1, v); break;
                    default: throw new ArgumentException($"지원하지 않는 바인딩 타입 {args[i]?.GetType().Name}");
                }
            }
        }

        protected override ColdRow[] Q(string sql, params object[] args)
        {
            var s = ColdStatement(sql);
            var rows = new List<ColdRow>();
            try
            {
                BindAll(s, args);
                int n = s.ColumnCount;
                while (s.Step())
                {
                    var row = new ColdRow();
                    for (int c = 0; c < n; c++)
                    {
                        if (s.ColNull(c)) continue;
                        switch (s.ColumnName(c))
                        {
                            case "A": row.A = s.ColLong(c); break; case "B": row.B = s.ColLong(c); break; case "C": row.C = s.ColLong(c); break;
                            case "D": row.D = s.ColLong(c); break; case "E": row.E = s.ColLong(c); break; case "F": row.F = s.ColLong(c); break;
                            case "G": row.G = s.ColLong(c); break; case "H": row.H = s.ColLong(c); break;
                            case "S": row.S = s.ColText(c); break; case "R": row.R = s.ColReal(c); break;
                        }
                    }
                    rows.Add(row);
                }
            }
            finally { s.Reset(); }
            return rows.ToArray();
        }

        protected override int X(string sql, params object[] args)
        {
            var s = ColdStatement(sql);
            try { BindAll(s, args); s.Drain(); }
            finally { s.Reset(); }
            return raw.sqlite3_changes(Db.Handle);
        }

        protected override void TxBegin() => Run(begin);
        protected override void TxCommit() => Run(commit);
        protected override void TxRollback() { if (raw.sqlite3_get_autocommit(Db.Handle) == 0) Run(rollback); }
    }

    public sealed partial class SqliteOrmSession
    {
        protected override ColdRow[] Q(string sql, params object[] args) => Db.Query<ColdRow>(sql, args).ToArray();
        protected override int X(string sql, params object[] args) => Db.Execute(sql, args);
        protected override void TxBegin() => Db.BeginTransaction();
        protected override void TxCommit() => Db.Commit();
        protected override void TxRollback() { if (Db.IsInTransaction) Db.Rollback(); }
    }

    /// <summary>
    /// SQLite Cold 기본 연산. Relational·Sparse는 기본 Runtime 테이블(Sparse의 Typed EAV 속성 테이블 포함)을, Document는 v2_entities.payload를 JSON 함수로 처리한다.
    /// Native와 ORM은 같은 SQL 문장을 쓰고 실행 방식(준비된 문장 캐시 / sqlite-net Query·Execute)만 다르다.
    /// </summary>
    public abstract partial class SqliteSessionBase
    {
        protected abstract ColdRow[] Q(string sql, params object[] args);
        protected abstract int X(string sql, params object[] args);
        protected abstract void TxBegin();
        protected abstract void TxCommit();
        protected abstract void TxRollback();

        const string P = "payload";
        const string Inv = "json_each(e.payload,'$.inventory')";

        ColdRow One(string sql, params object[] args) { var r = Q(sql, args); return r.Length == 0 ? null : r[0]; }

        void IColdStore.BeginUnit() => TxBegin();
        void IColdStore.CommitUnit() => TxCommit();
        void IColdStore.RollbackUnit() => TxRollback();

        // ---- Master ----
        bool IColdStore.TryItem(int itemId, out int itemType)
        {
            var r = One(IsDocument ? "SELECT payload->>'$.item_type' AS A FROM v2_item_definition WHERE document_id=?1" : "SELECT item_type AS A FROM v2_item_definition WHERE item_id=?1", itemId);
            itemType = r == null ? 0 : r.I('A'); return r != null;
        }

        bool IColdStore.TryCharacter(int definitionId, out int entityType, out int hp, out int mp, out int atk, out int def)
        {
            var r = One(IsDocument
                ? "SELECT payload->>'$.entity_type' AS A, payload->>'$.base_hp' AS B, payload->>'$.base_mp' AS C, payload->>'$.base_attack' AS D, payload->>'$.base_defense' AS E FROM v2_character_definition WHERE document_id=?1"
                : "SELECT entity_type AS A, base_hp AS B, base_mp AS C, base_attack AS D, base_defense AS E FROM v2_character_definition WHERE definition_id=?1", definitionId);
            if (r == null) { entityType = hp = mp = atk = def = 0; return false; }
            entityType = r.I('A'); hp = r.I('B'); mp = r.I('C'); atk = r.I('D'); def = r.I('E');
            return true;
        }

        bool IColdStore.TryStatusMax(int statusId, out int maxStacks)
        {
            var r = One(IsDocument ? "SELECT payload->>'$.max_stacks' AS A FROM v2_status_definition WHERE document_id=?1" : "SELECT max_stacks AS A FROM v2_status_definition WHERE status_id=?1", statusId);
            maxStacks = r == null ? 0 : r.I('A'); return r != null;
        }

        bool IColdStore.TryQuest(int questId, out int required)
        {
            var r = One(IsDocument ? "SELECT payload->>'$.required_progress' AS A FROM v2_quest_definition WHERE document_id=?1" : "SELECT required_progress AS A FROM v2_quest_definition WHERE quest_id=?1", questId);
            required = r == null ? 0 : r.I('A'); return r != null;
        }

        void IColdStore.QuestRewards(int questId, List<int> itemQty)
        {
            var rows = Q(IsDocument
                ? "SELECT payload->>'$.item_id' AS A, payload->>'$.quantity' AS B FROM v2_quest_reward WHERE document_id BETWEEN printf('%010d%010d',?1,1) AND printf('%010d%010d',?1,2147483647) ORDER BY document_id"
                : "SELECT item_id AS A, quantity AS B FROM v2_quest_reward WHERE quest_id=?1 ORDER BY item_id", questId);
            foreach (var r in rows) { itemQty.Add(r.I('A')); itemQty.Add(r.I('B')); }
        }

        bool IColdStore.ZoneExists(int zoneId) => One(IsDocument ? "SELECT 1 AS A FROM v2_zone_definition WHERE document_id=?1" : "SELECT 1 AS A FROM v2_zone_definition WHERE zone_id=?1", zoneId) != null;

        // ---- Runtime ----
        bool IColdStore.GetEntity(int entityId, out int hp, out int mp, out int maxHp, out int maxMp)
        {
            var r = One(IsDocument
                ? "SELECT payload->>'$.stats.current_hp' AS A, payload->>'$.stats.current_mp' AS B, payload->>'$.stats.max_hp' AS C, payload->>'$.stats.max_mp' AS D FROM v2_entities WHERE entity_id=?1"
                : "SELECT current_hp AS A, current_mp AS B, max_hp AS C, max_mp AS D FROM v2_entity_state WHERE entity_id=?1", entityId);
            if (r == null) { hp = mp = maxHp = maxMp = 0; return false; }
            hp = r.I('A'); mp = r.I('B'); maxHp = r.I('C'); maxMp = r.I('D');
            return true;
        }

        void IColdStore.SetVitals(int entityId, int hp, int mp, bool alive)
        {
            int n = IsDocument
                ? X("UPDATE v2_entities SET payload=json_set(payload,'$.stats.current_hp',?2,'$.stats.current_mp',?3,'$.stats.is_alive',json(CASE WHEN ?2>0 THEN 'true' ELSE 'false' END)) WHERE entity_id=?1", entityId, hp, mp)
                : X("UPDATE v2_entity_state SET current_hp=?2, current_mp=?3, is_alive=(?2>0) WHERE entity_id=?1", entityId, hp, mp);
            if (n != 1) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
        }

        void IColdStore.GetWorld(out long tick, out int turn, out int nextEntity, out int nextInventory, out int nextStatus)
        {
            var r = One("SELECT current_tick AS A, next_entity_id AS B, next_inventory_instance_id AS C, next_status_instance_id AS D, current_turn AS E FROM v2_world_state WHERE id=1");
            tick = r.A.Value; nextEntity = r.I('B'); nextInventory = r.I('C'); nextStatus = r.I('D'); turn = r.I('E');
        }

        void IColdStore.SetCounters(int nextEntity, int nextInventory, int nextStatus)
        {
            if (X("UPDATE v2_world_state SET next_entity_id=?1, next_inventory_instance_id=?2, next_status_instance_id=?3 WHERE id=1", nextEntity, nextInventory, nextStatus) != 1) throw new InvalidOperationException("WorldState 갱신 실패");
        }

        void IColdStore.AdvanceTick()
        {
            if (X("UPDATE v2_world_state SET current_tick=current_tick+1 WHERE id=1") != 1) throw new InvalidOperationException("CurrentTick 갱신 실패");
        }

        /// <summary>Document: 인벤토리 항목이 든 Entity와 배열 위치를 찾는다 (전체 문서 스캔).</summary>
        ColdRow FindInvDoc(int instanceId) => One($"SELECT e.entity_id AS A, i.key AS B, i.value->>'$.item_id' AS C, i.value->>'$.quantity' AS D FROM v2_entities e, {Inv} i WHERE i.value->>'$.instance_id'=?1", instanceId);

        bool IColdStore.GetInventory(int instanceId, out int ownerId, out int itemId, out int quantity)
        {
            var r = IsDocument ? FindInvDoc(instanceId) : One("SELECT owner_id AS A, item_id AS C, quantity AS D FROM v2_inventory_entry WHERE instance_id=?1", instanceId);
            if (r == null) { ownerId = itemId = quantity = 0; return false; }
            ownerId = r.I('A'); itemId = r.I('C'); quantity = r.I('D');
            return true;
        }

        void IColdStore.InsertInventory(int instanceId, int ownerId, int itemId, int quantity, int durability)
        {
            int n = IsDocument
                ? X("UPDATE v2_entities SET payload=json_insert(payload,'$.inventory[#]',json_object('instance_id',?2,'item_id',?3,'quantity',?4,'durability',?5)) WHERE entity_id=?1", ownerId, instanceId, itemId, quantity, durability)
                : X("INSERT INTO v2_inventory_entry(instance_id,owner_id,item_id,quantity,durability) VALUES(?1,?2,?3,?4,?5)", instanceId, ownerId, itemId, quantity, durability);
            if (n != 1) throw new InvalidOperationException($"InventoryEntry {instanceId} 삽입 실패");
        }

        void IColdStore.SetQuantity(int instanceId, int quantity)
        {
            int n;
            if (IsDocument)
            {
                var f = FindInvDoc(instanceId);
                n = X("UPDATE v2_entities SET payload=json_set(payload,'$.inventory['||?2||'].quantity',?3) WHERE entity_id=?1", f.I('A'), f.I('B'), quantity);
            }
            else n = X("UPDATE v2_inventory_entry SET quantity=?2 WHERE instance_id=?1", instanceId, quantity);
            if (n != 1) throw new InvalidOperationException($"InventoryEntry {instanceId} 갱신 실패");
        }

        void IColdStore.DeleteInventory(int instanceId)
        {
            int n;
            if (IsDocument)
            {
                var f = FindInvDoc(instanceId);
                n = X("UPDATE v2_entities SET payload=json_set(payload,'$.inventory',json((SELECT json_group_array(json(value)) FROM json_each(payload,'$.inventory') WHERE value->>'$.instance_id'<>?2))) WHERE entity_id=?1", f.I('A'), instanceId);
            }
            else n = X("DELETE FROM v2_inventory_entry WHERE instance_id=?1", instanceId);
            if (n != 1) throw new InvalidOperationException($"InventoryEntry {instanceId} 삭제 실패");
        }

        bool IColdStore.IsEquipped(int instanceId) => One(IsDocument
            ? "SELECT 1 AS A FROM v2_entities e, json_each(e.payload,'$.equipment') q WHERE q.value->>'$.instance_id'=?1 LIMIT 1"
            : "SELECT 1 AS A FROM v2_equipment_state WHERE instance_id=?1", instanceId) != null;

        int IColdStore.GetEquipment(int entityId, int slot)
        {
            var r = One(IsDocument
                ? "SELECT q.value->>'$.instance_id' AS A FROM v2_entities e, json_each(e.payload,'$.equipment') q WHERE e.entity_id=?1 AND q.value->>'$.slot_type'=?2"
                : "SELECT instance_id AS A FROM v2_equipment_state WHERE entity_id=?1 AND slot_type=?2", entityId, slot);
            return r == null ? 0 : r.I('A');
        }

        void IColdStore.SetEquipment(int entityId, int slot, int instanceId)
        {
            int n = IsDocument
                ? X("UPDATE v2_entities SET payload=json_set(payload,'$.equipment',json((SELECT json_group_array(json(v)) FROM (SELECT value AS v FROM json_each(payload,'$.equipment') WHERE value->>'$.slot_type'<>?2 UNION ALL SELECT json_object('slot_type',?2,'instance_id',?3))))) WHERE entity_id=?1", entityId, slot, instanceId)
                : X("INSERT INTO v2_equipment_state(entity_id,slot_type,instance_id) VALUES(?1,?2,?3) ON CONFLICT(entity_id,slot_type) DO UPDATE SET instance_id=excluded.instance_id", entityId, slot, instanceId);
            if (n != 1) throw new InvalidOperationException($"Equipment({entityId},{slot}) 갱신 실패");
        }

        void IColdStore.DeleteEquipment(int entityId, int slot)
        {
            if (IsDocument)
                X("UPDATE v2_entities SET payload=json_set(payload,'$.equipment',json((SELECT json_group_array(json(value)) FROM json_each(payload,'$.equipment') WHERE value->>'$.slot_type'<>?2))) WHERE entity_id=?1", entityId, slot);
            else X("DELETE FROM v2_equipment_state WHERE entity_id=?1 AND slot_type=?2", entityId, slot);
        }

        int IColdStore.StackSum(int entityId, int statusId)
        {
            var r = One(IsDocument
                ? "SELECT coalesce(sum(s.value->>'$.stacks'),0) AS A FROM v2_entities e, json_each(e.payload,'$.statuses') s WHERE e.entity_id=?1 AND s.value->>'$.status_id'=?2"
                : "SELECT coalesce(sum(stacks),0) AS A FROM v2_status_instance WHERE entity_id=?1 AND status_id=?2", entityId, statusId);
            return r.I('A');
        }

        void IColdStore.InsertStatus(int instanceId, int entityId, int statusId, int stacks, int remaining)
        {
            int n = IsDocument
                ? X("UPDATE v2_entities SET payload=json_insert(payload,'$.statuses[#]',json_object('instance_id',?2,'status_id',?3,'stacks',?4,'remaining_ticks',?5)) WHERE entity_id=?1", entityId, instanceId, statusId, stacks, remaining)
                : X("INSERT INTO v2_status_instance(instance_id,entity_id,status_id,stacks,remaining_ticks) VALUES(?1,?2,?3,?4,?5)", instanceId, entityId, statusId, stacks, remaining);
            if (n != 1) throw new InvalidOperationException($"StatusInstance {instanceId} 삽입 실패");
        }

        bool IColdStore.GetStatusOwner(int instanceId, out int entityId)
        {
            var r = One(IsDocument
                ? "SELECT e.entity_id AS A FROM v2_entities e, json_each(e.payload,'$.statuses') s WHERE s.value->>'$.instance_id'=?1"
                : "SELECT entity_id AS A FROM v2_status_instance WHERE instance_id=?1", instanceId);
            entityId = r == null ? 0 : r.I('A'); return r != null;
        }

        void IColdStore.DeleteStatus(int instanceId)
        {
            int n;
            if (IsDocument)
            {
                ((IColdStore)this).GetStatusOwner(instanceId, out int owner);
                n = X("UPDATE v2_entities SET payload=json_set(payload,'$.statuses',json((SELECT json_group_array(json(value)) FROM json_each(payload,'$.statuses') WHERE value->>'$.instance_id'<>?2))) WHERE entity_id=?1", owner, instanceId);
            }
            else n = X("DELETE FROM v2_status_instance WHERE instance_id=?1", instanceId);
            if (n != 1) throw new InvalidOperationException($"StatusInstance {instanceId} 삭제 실패");
        }

        bool IColdStore.GetQuest(int entityId, int questId, out int progress, out int state)
        {
            var r = One(IsDocument
                ? "SELECT q.value->>'$.progress' AS A, q.value->>'$.state' AS B FROM v2_entities e, json_each(e.payload,'$.quests') q WHERE e.entity_id=?1 AND q.value->>'$.quest_id'=?2"
                : "SELECT progress AS A, state AS B FROM v2_quest_state WHERE entity_id=?1 AND quest_id=?2", entityId, questId);
            if (r == null) { progress = state = 0; return false; }
            progress = r.I('A'); state = r.I('B');
            return true;
        }

        void IColdStore.SetQuest(int entityId, int questId, int progress, int state)
        {
            int n = IsDocument
                ? X("UPDATE v2_entities SET payload=json_set(payload,'$.quests['||(SELECT key FROM json_each(payload,'$.quests') WHERE value->>'$.quest_id'=?2)||'].progress',?3,'$.quests['||(SELECT key FROM json_each(payload,'$.quests') WHERE value->>'$.quest_id'=?2)||'].state',?4) WHERE entity_id=?1", entityId, questId, progress, state)
                : X("UPDATE v2_quest_state SET progress=?3, state=?4 WHERE entity_id=?1 AND quest_id=?2", entityId, questId, progress, state);
            if (n != 1) throw new InvalidOperationException($"Quest({entityId},{questId}) 갱신 실패");
        }

        void IColdStore.InsertEntity(int entityId, int definitionId, int entityType, int hp, int mp, int atk, int def, int zoneId, float x, float y, float z)
        {
            if (IsDocument)
            {
                X(@"INSERT INTO v2_entities(entity_id,payload) VALUES(?1, json_object('_id',?1,'definition_id',?2,'entity_type',?3,'level',1,
  'stats',json_object('current_hp',?4,'max_hp',?4,'current_mp',?5,'max_mp',?5,'attack',?6,'defense',?7,'is_alive',json(CASE WHEN ?4>0 THEN 'true' ELSE 'false' END)),
  'transform',json_object('zone_id',?8,'pos_x',?9,'pos_y',?10,'pos_z',?11),
  'inventory',json('[]'),'equipment',json('[]'),'statuses',json('[]'),'skills',json('[]'),'quests',json('[]'),'relations',json('[]'),'party_memberships',json('[]'),'attributes',json('[]')))",
                    entityId, definitionId, entityType, hp, mp, atk, def, zoneId, (double)x, (double)y, (double)z);
                return;
            }
            X("INSERT INTO v2_entity_state(entity_id,definition_id,entity_type,level,current_hp,max_hp,current_mp,max_mp,attack,defense,is_alive) VALUES(?1,?2,?3,1,?4,?4,?5,?5,?6,?7,(?4>0))", entityId, definitionId, entityType, hp, mp, atk, def);
            X("INSERT INTO v2_transform_state(entity_id,zone_id,pos_x,pos_y,pos_z) VALUES(?1,?2,?3,?4,?5)", entityId, zoneId, (double)x, (double)y, (double)z);
        }

        bool IColdStore.DeleteEntityCascade(int entityId, int[] removed)
        {
            Array.Clear(removed, 0, removed.Length);
            if (IsDocument)
            {
                var c = One(@"SELECT json_type(payload,'$.transform')='object' AS A, json_array_length(payload,'$.inventory') AS B, json_array_length(payload,'$.equipment') AS C,
  json_array_length(payload,'$.statuses') AS D, json_array_length(payload,'$.skills') AS E, json_array_length(payload,'$.quests') AS F,
  json_array_length(payload,'$.relations') AS G, json_array_length(payload,'$.party_memberships') + json_array_length(payload,'$.attributes') * 1000000 AS H
FROM v2_entities WHERE entity_id=?1", entityId);
                if (c == null) return false;
                int inbound = One("SELECT count(*) AS A FROM v2_entities e, json_each(e.payload,'$.relations') r WHERE e.entity_id<>?1 AND r.value->>'$.target_id'=?1", entityId).I('A');
                if (inbound > 0)
                    X("UPDATE v2_entities SET payload=json_set(payload,'$.relations',json((SELECT json_group_array(json(value)) FROM json_each(payload,'$.relations') WHERE value->>'$.target_id'<>?1))) WHERE entity_id<>?1 AND EXISTS (SELECT 1 FROM json_each(payload,'$.relations') WHERE value->>'$.target_id'=?1)", entityId);
                if (X("DELETE FROM v2_entities WHERE entity_id=?1", entityId) != 1) throw new InvalidOperationException($"Entity {entityId} 삭제 실패");
                int h = c.I('H');
                removed[0] = c.I('A'); removed[1] = c.I('B'); removed[2] = c.I('C'); removed[3] = c.I('D'); removed[4] = c.I('E'); removed[5] = c.I('F');
                removed[6] = c.I('G') + inbound; removed[7] = h % 1000000; removed[8] = h / 1000000; removed[9] = 1;
                return true;
            }
            if (One("SELECT 1 AS A FROM v2_entity_state WHERE entity_id=?1", entityId) == null) return false;
            removed[2] = X("DELETE FROM v2_equipment_state WHERE entity_id=?1", entityId);
            removed[3] = X("DELETE FROM v2_status_instance WHERE entity_id=?1", entityId);
            removed[4] = X("DELETE FROM v2_skill_state WHERE entity_id=?1", entityId);
            removed[5] = X("DELETE FROM v2_quest_state WHERE entity_id=?1", entityId);
            removed[6] = X("DELETE FROM v2_entity_relation WHERE source_id=?1 OR target_id=?1", entityId);
            removed[7] = X("DELETE FROM v2_party_member WHERE entity_id=?1", entityId);
            removed[8] = X("DELETE FROM v2_entity_attribute WHERE entity_id=?1", entityId);
            removed[1] = X("DELETE FROM v2_inventory_entry WHERE owner_id=?1", entityId);
            removed[0] = X("DELETE FROM v2_transform_state WHERE entity_id=?1", entityId);
            removed[9] = X("DELETE FROM v2_entity_state WHERE entity_id=?1", entityId);
            return true;
        }

        // ---- 질의 ----
        void IColdStore.FilterInventory(int ownerId, int minRarity, int itemType, HotResult r)
        {
            var rows = Q(IsDocument
                ? @"SELECT i.value->>'$.instance_id' AS A, i.value->>'$.item_id' AS B, i.value->>'$.quantity' AS C, i.value->>'$.durability' AS D, d.payload->>'$.rarity' AS E, d.payload->>'$.item_type' AS F
FROM v2_entities e, json_each(e.payload,'$.inventory') i JOIN v2_item_definition d ON d.document_id = i.value->>'$.item_id'
WHERE e.entity_id=?1 AND (d.payload->>'$.rarity')>=?2 AND (?3=0 OR (d.payload->>'$.item_type')=?3) ORDER BY A"
                : @"SELECT i.instance_id AS A, i.item_id AS B, i.quantity AS C, i.durability AS D, d.rarity AS E, d.item_type AS F
FROM v2_inventory_entry i JOIN v2_item_definition d ON d.item_id=i.item_id
WHERE i.owner_id=?1 AND d.rarity>=?2 AND (?3=0 OR d.item_type=?3) ORDER BY i.instance_id", ownerId, minRarity, itemType);
            foreach (var x in rows) { r.Items.Add(x.I('A')); r.Items.Add(x.I('B')); r.Items.Add(x.I('C')); r.Items.Add(x.I('D')); r.Items.Add(x.I('E')); r.Items.Add(x.I('F')); }
        }

        void IColdStore.SearchItems(int minRarity, int maxLevel, int itemType, HotResult r)
        {
            var rows = Q(IsDocument
                ? "SELECT document_id AS A, payload->>'$.rarity' AS B, payload->>'$.required_level' AS C, payload->>'$.price' AS D, payload->>'$.name' AS S FROM v2_item_definition WHERE (payload->>'$.rarity')>=?1 AND (payload->>'$.required_level')<=?2 AND (?3=0 OR (payload->>'$.item_type')=?3) ORDER BY D, A"
                : "SELECT item_id AS A, rarity AS B, required_level AS C, price AS D, name AS S FROM v2_item_definition WHERE rarity>=?1 AND required_level<=?2 AND (?3=0 OR item_type=?3) ORDER BY price, item_id", minRarity, maxLevel, itemType);
            foreach (var x in rows) { r.Items.Add(x.I('A')); r.Items.Add(x.I('B')); r.Items.Add(x.I('C')); r.Items.Add(x.I('D')); r.Names.Add(x.S); }
        }

        void IColdStore.PartyAggregate(int partyId, HotResult r)
        {
            var x = One(IsDocument
                ? @"SELECT count(*) AS A, coalesce(sum(e.payload->>'$.stats.is_alive'),0) AS B, coalesce(sum(e.payload->>'$.stats.current_hp'),0) AS C, coalesce(sum(e.payload->>'$.stats.max_hp'),0) AS D,
  coalesce(sum(e.payload->>'$.stats.current_mp'),0) AS E, coalesce(sum(e.payload->>'$.stats.attack'),0) AS F, coalesce(sum(e.payload->>'$.stats.defense'),0) AS G
FROM v2_entities e, json_each(e.payload,'$.party_memberships') p WHERE p.value->>'$.party_id'=?1"
                : @"SELECT count(*) AS A, coalesce(sum(e.is_alive),0) AS B, coalesce(sum(e.current_hp),0) AS C, coalesce(sum(e.max_hp),0) AS D, coalesce(sum(e.current_mp),0) AS E,
  coalesce(sum(e.attack),0) AS F, coalesce(sum(e.defense),0) AS G
FROM v2_party_member p JOIN v2_entity_state e ON e.entity_id=p.entity_id WHERE p.party_id=?1", partyId);
            r.V0 = x.I('A'); r.V1 = x.I('B');
            ColdOps.Put64(r, x.C.Value); ColdOps.Put64(r, x.D.Value); ColdOps.Put64(r, x.E.Value); ColdOps.Put64(r, x.F.Value); ColdOps.Put64(r, x.G.Value);
        }

        void IColdStore.WorldAggregate(HotResult r)
        {
            var x = One(IsDocument
                ? "SELECT count(*) AS A, coalesce(sum(payload->>'$.stats.is_alive'),0) AS B, coalesce(sum(payload->>'$.stats.current_hp'),0) AS C, coalesce(sum(payload->>'$.stats.current_mp'),0) AS D FROM v2_entities"
                : "SELECT count(*) AS A, coalesce(sum(is_alive),0) AS B, coalesce(sum(current_hp),0) AS C, coalesce(sum(current_mp),0) AS D FROM v2_entity_state");
            r.V0 = x.I('A'); r.V1 = x.I('B');
            ColdOps.Put64(r, x.C.Value); ColdOps.Put64(r, x.D.Value);
            var zones = Q(IsDocument
                ? "SELECT payload->>'$.transform.zone_id' AS A, count(*) AS B FROM v2_entities WHERE json_type(payload,'$.transform')='object' GROUP BY A ORDER BY A"
                : "SELECT zone_id AS A, count(*) AS B FROM v2_transform_state GROUP BY zone_id ORDER BY zone_id");
            foreach (var z in zones) { r.Items.Add(z.I('A')); r.Items.Add(z.I('B')); }
        }
    }
}
