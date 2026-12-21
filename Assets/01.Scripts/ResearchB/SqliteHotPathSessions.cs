using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SQLite;
using SQLitePCL;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>
    /// SQLite Hot-Path SQL. Native와 ORM이 같은 문장(의미·인덱스·트랜잭션 범위)을 쓴다. 별칭은 ORM DTO 속성 이름이다.
    /// Relational·Sparse는 같은 기본 Runtime 테이블을 쓰고(Sparse EAV는 건드리지 않고 보존), Document는 v2_entities.payload를 JSON 함수로 처리한다.
    /// </summary>
    public sealed class SqliteHotSql
    {
        public string Hp, Damage, SetPos, Stats, MainHand, EntityExists, Range, Index, IndexName;
        // Relational: 상태·쿨다운을 키로 직접 갱신. Document: 배열 위치를 찾은 뒤 json_set/json_remove.
        public string StatusDecrement, StatusDelete, StatusFind, StatusSet, StatusRemove;
        public string CooldownFind, CooldownSet;
        public string PeekPos, PeekStatus;

        public static readonly SqliteHotSql Relational = new SqliteHotSql
        {
            Hp = "SELECT current_hp AS Hp FROM v2_entity_state WHERE entity_id = ?1",
            Damage = "UPDATE v2_entity_state SET current_hp = max(current_hp - ?2, 0), is_alive = (current_hp - ?2 > 0) WHERE entity_id = ?1 RETURNING current_hp AS Hp, is_alive AS Alive",
            SetPos = "UPDATE v2_transform_state SET pos_x = ?2, pos_y = ?3 WHERE entity_id = ?1",
            Stats = "SELECT level AS Level, current_hp AS Hp, max_hp AS MaxHp, current_mp AS Mp, max_mp AS MaxMp, attack AS Attack, defense AS Defense, is_alive AS Alive FROM v2_entity_state WHERE entity_id = ?1",
            MainHand = @"SELECT i.instance_id AS InstanceId, i.item_id AS ItemId, i.durability AS Durability, f.effect_id AS EffectId, f.effect_type AS EffectType, f.value AS EffectValue
FROM v2_equipment_state q
JOIN v2_inventory_entry i ON i.instance_id = q.instance_id AND i.owner_id = q.entity_id
JOIN v2_item_definition d ON d.item_id = i.item_id
LEFT JOIN v2_item_effect_link l ON l.item_id = d.item_id
LEFT JOIN v2_effect_definition f ON f.effect_id = l.effect_id
WHERE q.entity_id = ?1 AND q.slot_type = 1
ORDER BY l.effect_id",
            EntityExists = "SELECT 1 AS One FROM v2_entity_state WHERE entity_id = ?1",
            StatusDecrement = "UPDATE v2_status_instance SET remaining_ticks = remaining_ticks - 1 WHERE instance_id = ?2 AND entity_id = ?1 AND remaining_ticks > 1 RETURNING remaining_ticks AS Remaining",
            StatusDelete = "DELETE FROM v2_status_instance WHERE instance_id = ?2 AND entity_id = ?1 RETURNING 0 AS Remaining",
            CooldownFind = "SELECT skill_id AS Slot, remaining_cooldown AS Cooldown FROM v2_skill_state WHERE entity_id = ?1 AND skill_id = ?2",
            CooldownSet = "UPDATE v2_skill_state SET remaining_cooldown = ?3 WHERE entity_id = ?1 AND skill_id = ?2",
            Range = "SELECT entity_id AS EntityId FROM v2_transform_state WHERE zone_id = ?1 AND pos_x BETWEEN ?2 AND ?3 AND pos_y BETWEEN ?4 AND ?5 ORDER BY entity_id",
            IndexName = "p4_ix_zone",
            Index = "CREATE INDEX p4_ix_zone ON v2_transform_state (zone_id)",
            PeekPos = "SELECT pos_x, pos_y FROM v2_transform_state WHERE entity_id = ?1",
            PeekStatus = "SELECT remaining_ticks FROM v2_status_instance WHERE instance_id = ?2 AND entity_id = ?1",
        };

        const string P = "payload";

        public static readonly SqliteHotSql Document = new SqliteHotSql
        {
            Hp = $"SELECT {P} ->> '$.stats.current_hp' AS Hp FROM v2_entities WHERE entity_id = ?1",
            // JSON Boolean은 json('true'/'false')로 써서 정수로 바꾸지 않는다.
            Damage = $@"UPDATE v2_entities SET {P} = json_set({P},
  '$.stats.current_hp', max(({P} ->> '$.stats.current_hp') - ?2, 0),
  '$.stats.is_alive', json(CASE WHEN ({P} ->> '$.stats.current_hp') - ?2 > 0 THEN 'true' ELSE 'false' END))
WHERE entity_id = ?1 RETURNING {P} ->> '$.stats.current_hp' AS Hp, {P} ->> '$.stats.is_alive' AS Alive",
            SetPos = $"UPDATE v2_entities SET {P} = json_set({P}, '$.transform.pos_x', ?2, '$.transform.pos_y', ?3) WHERE entity_id = ?1 AND json_type({P}, '$.transform') = 'object'",
            Stats = $@"SELECT {P} ->> '$.level' AS Level, {P} ->> '$.stats.current_hp' AS Hp, {P} ->> '$.stats.max_hp' AS MaxHp,
  {P} ->> '$.stats.current_mp' AS Mp, {P} ->> '$.stats.max_mp' AS MaxMp, {P} ->> '$.stats.attack' AS Attack,
  {P} ->> '$.stats.defense' AS Defense, {P} ->> '$.stats.is_alive' AS Alive
FROM v2_entities WHERE entity_id = ?1",
            // 복합 키 Master 문서의 document_id = D10(ItemId) + D10(EffectId): 같은 아이템의 링크가 EffectId 순으로 이어진다.
            MainHand = $@"SELECT w.instance_id AS InstanceId, w.item_id AS ItemId, w.durability AS Durability,
  f.document_id AS EffectId, f.{P} ->> '$.effect_type' AS EffectType, f.{P} ->> '$.value' AS EffectValue
FROM (SELECT inv.value ->> '$.instance_id' AS instance_id, inv.value ->> '$.item_id' AS item_id, inv.value ->> '$.durability' AS durability
      FROM v2_entities e, json_each(e.{P}, '$.equipment') eq, json_each(e.{P}, '$.inventory') inv
      WHERE e.entity_id = ?1 AND eq.value ->> '$.slot_type' = 1 AND inv.value ->> '$.instance_id' = eq.value ->> '$.instance_id') w
JOIN v2_item_definition d ON d.document_id = w.item_id
LEFT JOIN v2_item_effect_link l ON l.document_id BETWEEN printf('%010d%010d', w.item_id, 1) AND printf('%010d%010d', w.item_id, 2147483647)
LEFT JOIN v2_effect_definition f ON f.document_id = l.{P} ->> '$.effect_id'
ORDER BY l.document_id",
            EntityExists = "SELECT 1 AS One FROM v2_entities WHERE entity_id = ?1",
            StatusFind = $"SELECT s.key AS Slot, s.value ->> '$.remaining_ticks' AS Remaining FROM v2_entities e, json_each(e.{P}, '$.statuses') s WHERE e.entity_id = ?1 AND s.value ->> '$.instance_id' = ?2",
            StatusSet = $"UPDATE v2_entities SET {P} = json_set({P}, '$.statuses[' || ?2 || '].remaining_ticks', ?3) WHERE entity_id = ?1",
            StatusRemove = $"UPDATE v2_entities SET {P} = json_remove({P}, '$.statuses[' || ?2 || ']') WHERE entity_id = ?1",
            CooldownFind = $"SELECT s.key AS Slot, s.value ->> '$.remaining_cooldown' AS Cooldown FROM v2_entities e, json_each(e.{P}, '$.skills') s WHERE e.entity_id = ?1 AND s.value ->> '$.skill_id' = ?2",
            CooldownSet = $"UPDATE v2_entities SET {P} = json_set({P}, '$.skills[' || ?2 || '].remaining_cooldown', ?3) WHERE entity_id = ?1",
            Range = $@"SELECT entity_id AS EntityId FROM v2_entities
WHERE json_extract({P}, '$.transform.zone_id') = ?1
  AND json_extract({P}, '$.transform.pos_x') BETWEEN ?2 AND ?3
  AND json_extract({P}, '$.transform.pos_y') BETWEEN ?4 AND ?5
ORDER BY entity_id",
            IndexName = "p4_ix_zone",
            Index = $"CREATE INDEX p4_ix_zone ON v2_entities (json_extract({P}, '$.transform.zone_id'))",
            PeekPos = $"SELECT {P} ->> '$.transform.pos_x', {P} ->> '$.transform.pos_y' FROM v2_entities WHERE entity_id = ?1 AND json_type({P}, '$.transform') = 'object'",
            PeekStatus = $"SELECT s.value ->> '$.remaining_ticks' FROM v2_entities e, json_each(e.{P}, '$.statuses') s WHERE e.entity_id = ?1 AND s.value ->> '$.instance_id' = ?2",
        };

        public static SqliteHotSql For(DataShape shape) => shape == DataShape.Document ? Document : Relational;
    }

    /// <summary>SQLite 공통: 읽기 전용 원본 → :memory: backup 적재, 인덱스 준비, 임시 파일 내보내기.</summary>
    public abstract partial class SqliteSessionBase : HotPathSession, IColdStore
    {
        protected readonly SQLiteConnection Db;
        protected readonly SqliteHotSql Sql;
        protected readonly bool IsDocument;
        readonly DataShape shape;
        readonly IV2FormatBuilder builder;
        public DataShape ShapeKind => shape;

        public override string Shape => shape.ToString();

        protected SqliteSessionBase(string dbPath, DataShape shape)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("SQLite 원본 없음", dbPath);
            this.shape = shape;
            Sql = SqliteHotSql.For(shape);
            IsDocument = shape == DataShape.Document;
            builder = shape == DataShape.Relational ? new SqliteV2FormatBuilder() : shape == DataShape.Document ? (IV2FormatBuilder)new SqliteDocumentV2FormatBuilder() : new SqliteSparseV2FormatBuilder();

            long t = Stopwatch.GetTimestamp();
            Db = new SQLiteConnection(":memory:", SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create);
            try
            {
                Backup(dbPath, Db.Handle);
                Complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity), Db.ExecuteScalar<string>("SELECT complexity FROM v2_artifact_meta WHERE id=1"));
                HydrationMs = Ms(t);
                t = Stopwatch.GetTimestamp();
                Db.Execute("PRAGMA foreign_keys = ON");
                if (Db.ExecuteScalar<long>("PRAGMA foreign_keys") != 1) throw new InvalidOperationException("PRAGMA foreign_keys 활성화 실패");
                Db.Execute(Sql.Index);
                PrepareStatements();
                PrepareMs = Ms(t);
            }
            catch
            {
                Db.Dispose();
                throw;
            }
        }

        protected virtual void PrepareStatements() { }

        /// <summary>측정 밖 검증용: 실제 메모리 DB의 Range 대상 테이블에 만들어진 명시적 인덱스.</summary>
        public List<string> InspectRangeIndexes()
        {
            string table = IsDocument ? "v2_entities" : "v2_transform_state";
            var definitions = new List<string>();
            foreach (var row in SqliteV2FormatBuilder.Query(Db, $"SELECT sql FROM sqlite_schema WHERE type = 'index' AND tbl_name = '{table}' AND sql IS NOT NULL ORDER BY name"))
                definitions.Add((string)row[0]);
            return definitions;
        }

        /// <summary>측정 밖 검증용: 이 연결에서 변경된 행의 누적 수.</summary>
        public long TotalChanges => Db.ExecuteScalar<long>("SELECT total_changes()");

        /// <summary>원본을 SQLITE_OPEN_READONLY로 열어 sqlite3_backup_init/step(-1)/finish로 목적지 핸들에 복사한다.</summary>
        static void Backup(string sourcePath, sqlite3 destination)
        {
            int rc = raw.sqlite3_open_v2(sourcePath, out sqlite3 source, raw.SQLITE_OPEN_READONLY, null);
            try
            {
                if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"원본 읽기 전용 열기 실패 (rc={rc}): {sourcePath}");
                CopyDatabase(source, destination);
            }
            finally
            {
                raw.sqlite3_close_v2(source);
            }
        }

        static void CopyDatabase(sqlite3 source, sqlite3 destination)
        {
            var backup = raw.sqlite3_backup_init(destination, "main", source, "main");
            if (backup == null || backup.IsInvalid)
                throw new InvalidOperationException("sqlite3_backup_init 실패: " + raw.sqlite3_errmsg(destination).utf8_to_string());
            int step = raw.sqlite3_backup_step(backup, -1);
            int finish = raw.sqlite3_backup_finish(backup);
            if (step != raw.SQLITE_DONE || finish != raw.SQLITE_OK)
                throw new InvalidOperationException($"sqlite3_backup 실패 (step={step}, finish={finish}): {raw.sqlite3_errmsg(destination).utf8_to_string()}");
        }

        /// <summary>측정 밖: 메모리 DB를 임시 파일로 backup하고 세션 전용 인덱스를 지운 뒤 기존 Builder.Read로 복원한다.</summary>
        public override CanonicalDataSet ExportState(string scratchDirectory)
        {
            Directory.CreateDirectory(scratchDirectory);
            string path = Path.Combine(scratchDirectory, $"export-{Guid.NewGuid():N}.db");
            try
            {
                int rc = raw.sqlite3_open_v2(path, out sqlite3 file, raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE, null);
                try
                {
                    if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"내보내기 파일 열기 실패 (rc={rc})");
                    CopyDatabase(Db.Handle, file);
                    foreach (var sql in new[] { $"DROP INDEX {Sql.IndexName}" })
                    {
                        rc = raw.sqlite3_exec(file, sql, out string error);
                        if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"{sql} 실패: {error}");
                    }
                }
                finally
                {
                    raw.sqlite3_close_v2(file);
                }
                return builder.Read(path).Data;
            }
            finally
            {
                foreach (var f in new[] { path, path + "-journal" })
                    if (File.Exists(f)) File.Delete(f);
            }
        }

        public override bool PeekPosition(int entityId, out float x, out float y)
        {
            x = y = 0;
            var rows = SqliteV2FormatBuilder.Query(Db, Sql.PeekPos.Replace("?1", entityId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if (rows.Count == 0) return false;
            x = (float)Convert.ToDouble(rows[0][0], System.Globalization.CultureInfo.InvariantCulture);
            y = (float)Convert.ToDouble(rows[0][1], System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        public override bool PeekStatus(int entityId, int statusInstanceId, out int remaining)
        {
            remaining = 0;
            var sql = Sql.PeekStatus.Replace("?1", entityId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("?2", statusInstanceId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var rows = SqliteV2FormatBuilder.Query(Db, sql);
            if (rows.Count == 0) return false;
            remaining = Convert.ToInt32(rows[0][0], System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        public override void Dispose() => Db.Dispose();
    }

    // =====================================================================
    // SQLite Native: :memory: + 재사용 Prepared Statement
    // =====================================================================

    /// <summary>준비된 문장 하나. 사용 후 항상 reset·clear_bindings 한다.</summary>
    sealed partial class NativeStatement : IDisposable
    {
        readonly sqlite3 db;
        readonly sqlite3_stmt stmt;

        public NativeStatement(sqlite3 db, string sql)
        {
            this.db = db;
            int rc = raw.sqlite3_prepare_v2(db, sql, out stmt);
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"prepare 실패 (rc={rc}): {raw.sqlite3_errmsg(db).utf8_to_string()} — {sql}");
        }

        public void Int(int index, int value) => Check(raw.sqlite3_bind_int(stmt, index, value), "bind int");
        public void Real(int index, double value) => Check(raw.sqlite3_bind_double(stmt, index, value), "bind double");

        public bool Step()
        {
            int rc = raw.sqlite3_step(stmt);
            if (rc == raw.SQLITE_ROW) return true;
            if (rc == raw.SQLITE_DONE) return false;
            throw new InvalidOperationException($"step 실패 (rc={rc}, ext={raw.sqlite3_extended_errcode(db)}): {raw.sqlite3_errmsg(db).utf8_to_string()}");
        }

        /// <summary>남은 행을 모두 소비한다 (RETURNING 문 완료).</summary>
        public void Drain() { while (Step()) { } }

        public int Col(int i) => raw.sqlite3_column_int(stmt, i);
        public bool IsNull(int i) => raw.sqlite3_column_type(stmt, i) == raw.SQLITE_NULL;

        public void Reset()
        {
            raw.sqlite3_reset(stmt);
            raw.sqlite3_clear_bindings(stmt);
        }

        void Check(int rc, string what)
        {
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"{what} 실패 (rc={rc}): {raw.sqlite3_errmsg(db).utf8_to_string()}");
        }

        public void Dispose() => raw.sqlite3_finalize(stmt);
    }

    public sealed partial class SqliteNativeSession : SqliteSessionBase
    {
        NativeStatement hp, damage, setPos, stats, mainHand, exists, range, begin, commit, rollback;
        NativeStatement statusDec, statusDel, statusFind, statusSet, statusRemove, cooldownFind, cooldownSet;
        readonly List<NativeStatement> all = new List<NativeStatement>();

        public override string Engine => "SQLiteNative";

        public SqliteNativeSession(string dbPath, DataShape shape) : base(dbPath, shape) { }

        NativeStatement Prepare(string sql)
        {
            if (sql == null) return null;
            var s = new NativeStatement(Db.Handle, sql);
            all.Add(s);
            return s;
        }

        protected override void PrepareStatements()
        {
            hp = Prepare(Sql.Hp); damage = Prepare(Sql.Damage); setPos = Prepare(Sql.SetPos); stats = Prepare(Sql.Stats);
            mainHand = Prepare(Sql.MainHand); exists = Prepare(Sql.EntityExists); range = Prepare(Sql.Range);
            begin = Prepare("BEGIN"); commit = Prepare("COMMIT"); rollback = Prepare("ROLLBACK");
            statusDec = Prepare(Sql.StatusDecrement); statusDel = Prepare(Sql.StatusDelete);
            statusFind = Prepare(Sql.StatusFind); statusSet = Prepare(Sql.StatusSet); statusRemove = Prepare(Sql.StatusRemove);
            cooldownFind = Prepare(Sql.CooldownFind); cooldownSet = Prepare(Sql.CooldownSet);
        }

        static void Run(NativeStatement s) { try { s.Drain(); } finally { s.Reset(); } }

        protected override void GetHp(int entityId, HotResult r)
        {
            try
            {
                hp.Int(1, entityId);
                if (hp.Step()) { r.Status = HotCode.Ok; r.V0 = hp.Col(0); }
            }
            finally { hp.Reset(); }
        }

        bool Damage(int entityId, int amount, HotResult r)
        {
            try
            {
                damage.Int(1, entityId); damage.Int(2, amount);
                if (!damage.Step()) return false;
                r.V0 = damage.Col(0); r.V1 = damage.Col(1);
                damage.Drain();
                return true;
            }
            finally { damage.Reset(); }
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            if (Damage(entityId, amount, r)) r.Status = HotCode.Ok;
        }

        bool Move(int entityId, float x, float y)
        {
            try
            {
                setPos.Int(1, entityId); setPos.Real(2, x); setPos.Real(3, y);
                setPos.Drain();
            }
            finally { setPos.Reset(); }
            return raw.sqlite3_changes(Db.Handle) == 1;
        }

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (Move(entityId, x, y)) r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            try
            {
                stats.Int(1, entityId);
                if (!stats.Step()) return;
                r.Status = HotCode.Ok;
                r.V0 = stats.Col(0); r.V1 = stats.Col(1); r.V2 = stats.Col(2); r.V3 = stats.Col(3);
                r.V4 = stats.Col(4); r.V5 = stats.Col(5); r.V6 = stats.Col(6); r.V7 = stats.Col(7);
            }
            finally { stats.Reset(); }
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            try
            {
                mainHand.Int(1, entityId);
                while (mainHand.Step())
                {
                    if (r.Status == HotCode.NotFound) { r.Status = HotCode.Ok; r.V0 = mainHand.Col(0); r.V1 = mainHand.Col(1); r.V2 = mainHand.Col(2); }
                    if (!mainHand.IsNull(3)) { r.Items.Add(mainHand.Col(3)); r.Items.Add(mainHand.Col(4)); r.Items.Add(mainHand.Col(5)); }
                }
            }
            finally { mainHand.Reset(); }
            if (r.Status == HotCode.Ok) return;
            try
            {
                exists.Int(1, entityId);
                if (exists.Step()) r.Status = HotCode.NotEquipped;
            }
            finally { exists.Reset(); }
        }

        /// <summary>Status 결과: Ok(감소)/Expired(제거)/NotFound. r.V0 = 남은 틱.</summary>
        void Tick(int entityId, int instanceId, HotResult r)
        {
            if (!IsDocument)
            {
                try
                {
                    statusDec.Int(1, entityId); statusDec.Int(2, instanceId);
                    if (statusDec.Step()) { r.Status = HotCode.Ok; r.V0 = statusDec.Col(0); statusDec.Drain(); return; }
                }
                finally { statusDec.Reset(); }
                try
                {
                    statusDel.Int(1, entityId); statusDel.Int(2, instanceId);
                    if (statusDel.Step()) { r.Status = HotCode.Expired; r.V0 = 0; statusDel.Drain(); }
                }
                finally { statusDel.Reset(); }
                return;
            }

            int slot, remaining;
            try
            {
                statusFind.Int(1, entityId); statusFind.Int(2, instanceId);
                if (!statusFind.Step()) return;
                slot = statusFind.Col(0); remaining = statusFind.Col(1);
            }
            finally { statusFind.Reset(); }
            if (remaining > 1)
            {
                statusSet.Int(1, entityId); statusSet.Int(2, slot); statusSet.Int(3, remaining - 1);
                Run(statusSet);
                r.Status = HotCode.Ok; r.V0 = remaining - 1;
            }
            else
            {
                statusRemove.Int(1, entityId); statusRemove.Int(2, slot);
                Run(statusRemove);
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r) => Tick(entityId, statusInstanceId, r);

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            int slot, cd;
            try
            {
                cooldownFind.Int(1, entityId); cooldownFind.Int(2, skillId);
                if (!cooldownFind.Step()) return;
                slot = cooldownFind.Col(0); cd = cooldownFind.Col(1);
            }
            finally { cooldownFind.Reset(); }
            if (cd > 0)
            {
                cooldownSet.Int(1, entityId); cooldownSet.Int(2, slot); cooldownSet.Int(3, cd - 1);
                Run(cooldownSet);
                cd--;
            }
            r.Status = HotCode.Ok; r.V0 = cd;
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            Run(begin);
            try
            {
                for (int i = start; i < start + count; i++)
                    if (!Move(ids[i], xs[i], ys[i]))
                    {
                        Run(rollback);
                        r.Status = HotCode.RolledBack;
                        return;
                    }
                Run(commit);
            }
            catch
            {
                if (raw.sqlite3_get_autocommit(Db.Handle) == 0) Run(rollback);
                throw;
            }
            r.Status = HotCode.Ok; r.V0 = count;
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            try
            {
                range.Int(1, zoneId); range.Real(2, minX); range.Real(3, maxX); range.Real(4, minY); range.Real(5, maxY);
                while (range.Step()) r.Items.Add(range.Col(0));
            }
            finally { range.Reset(); }
            r.Status = HotCode.Ok; r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            Run(begin);
            try
            {
                if (!Damage(entityId, amount, r)) { Run(rollback); r.Clear(); r.Status = HotCode.RolledBack; return; }
                int hpAfter = r.V0, alive = r.V1;
                r.Status = HotCode.NotFound;
                Tick(entityId, statusInstanceId, r);
                if (r.Status == HotCode.NotFound) { Run(rollback); r.Clear(); r.Status = HotCode.RolledBack; return; }
                Run(commit);
                r.V3 = r.Status; r.V2 = r.V0;
                r.Status = HotCode.Ok; r.V0 = hpAfter; r.V1 = alive;
            }
            catch
            {
                if (raw.sqlite3_get_autocommit(Db.Handle) == 0) Run(rollback);
                throw;
            }
        }

        public override void Dispose()
        {
            foreach (var s in all) s.Dispose();
            all.Clear();
            foreach (var s in coldCache.Values) s.Dispose();
            coldCache.Clear();
            base.Dispose();
        }
    }

    // =====================================================================
    // SQLite ORM: :memory: + sqlite-net Query/Execute/DTO
    // =====================================================================

    public sealed partial class SqliteOrmSession : SqliteSessionBase
    {
        sealed class HpDto { public int Hp { get; set; } }
        sealed class DamageDto { public int Hp { get; set; } public bool Alive { get; set; } }
        sealed class StatsDto
        {
            public int Level { get; set; } public int Hp { get; set; } public int MaxHp { get; set; } public int Mp { get; set; }
            public int MaxMp { get; set; } public int Attack { get; set; } public int Defense { get; set; } public bool Alive { get; set; }
        }
        sealed class WeaponDto
        {
            public int InstanceId { get; set; } public int ItemId { get; set; } public int Durability { get; set; }
            public int? EffectId { get; set; } public int? EffectType { get; set; } public int? EffectValue { get; set; }
        }
        sealed class OneDto { public int One { get; set; } }
        sealed class RemainingDto { public int Remaining { get; set; } }
        sealed class SlotRemainingDto { public int Slot { get; set; } public int Remaining { get; set; } }
        sealed class SlotCooldownDto { public int Slot { get; set; } public int Cooldown { get; set; } }
        sealed class IdDto { public int EntityId { get; set; } }

        public override string Engine => "SQLiteORM";

        public SqliteOrmSession(string dbPath, DataShape shape) : base(dbPath, shape) { }

        protected override void GetHp(int entityId, HotResult r)
        {
            var rows = Db.Query<HpDto>(Sql.Hp, entityId);
            if (rows.Count == 0) return;
            r.Status = HotCode.Ok; r.V0 = rows[0].Hp;
        }

        bool Damage(int entityId, int amount, HotResult r)
        {
            var rows = Db.Query<DamageDto>(Sql.Damage, entityId, amount);
            if (rows.Count == 0) return false;
            r.V0 = rows[0].Hp; r.V1 = rows[0].Alive ? 1 : 0;
            return true;
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            if (Damage(entityId, amount, r)) r.Status = HotCode.Ok;
        }

        bool Move(int entityId, float x, float y) => Db.Execute(Sql.SetPos, entityId, (double)x, (double)y) == 1;

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (Move(entityId, x, y)) r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            var rows = Db.Query<StatsDto>(Sql.Stats, entityId);
            if (rows.Count == 0) return;
            var s = rows[0];
            r.Status = HotCode.Ok;
            r.V0 = s.Level; r.V1 = s.Hp; r.V2 = s.MaxHp; r.V3 = s.Mp; r.V4 = s.MaxMp; r.V5 = s.Attack; r.V6 = s.Defense; r.V7 = s.Alive ? 1 : 0;
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            var rows = Db.Query<WeaponDto>(Sql.MainHand, entityId);
            if (rows.Count == 0)
            {
                if (Db.Query<OneDto>(Sql.EntityExists, entityId).Count > 0) r.Status = HotCode.NotEquipped;
                return;
            }
            r.Status = HotCode.Ok; r.V0 = rows[0].InstanceId; r.V1 = rows[0].ItemId; r.V2 = rows[0].Durability;
            foreach (var w in rows)
                if (w.EffectId.HasValue) { r.Items.Add(w.EffectId.Value); r.Items.Add(w.EffectType.Value); r.Items.Add(w.EffectValue.Value); }
        }

        void Tick(int entityId, int instanceId, HotResult r)
        {
            if (!IsDocument)
            {
                var dec = Db.Query<RemainingDto>(Sql.StatusDecrement, entityId, instanceId);
                if (dec.Count > 0) { r.Status = HotCode.Ok; r.V0 = dec[0].Remaining; return; }
                if (Db.Query<RemainingDto>(Sql.StatusDelete, entityId, instanceId).Count > 0) { r.Status = HotCode.Expired; r.V0 = 0; }
                return;
            }
            var found = Db.Query<SlotRemainingDto>(Sql.StatusFind, entityId, instanceId);
            if (found.Count == 0) return;
            int slot = found[0].Slot, remaining = found[0].Remaining;
            if (remaining > 1)
            {
                Db.Execute(Sql.StatusSet, entityId, slot, remaining - 1);
                r.Status = HotCode.Ok; r.V0 = remaining - 1;
            }
            else
            {
                Db.Execute(Sql.StatusRemove, entityId, slot);
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r) => Tick(entityId, statusInstanceId, r);

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            var found = Db.Query<SlotCooldownDto>(Sql.CooldownFind, entityId, skillId);
            if (found.Count == 0) return;
            int cd = found[0].Cooldown;
            if (cd > 0)
            {
                Db.Execute(Sql.CooldownSet, entityId, found[0].Slot, cd - 1);
                cd--;
            }
            r.Status = HotCode.Ok; r.V0 = cd;
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            Db.BeginTransaction();
            try
            {
                for (int i = start; i < start + count; i++)
                    if (!Move(ids[i], xs[i], ys[i]))
                    {
                        Db.Rollback();
                        r.Status = HotCode.RolledBack;
                        return;
                    }
                Db.Commit();
            }
            catch
            {
                if (Db.IsInTransaction) Db.Rollback();
                throw;
            }
            r.Status = HotCode.Ok; r.V0 = count;
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            foreach (var row in Db.Query<IdDto>(Sql.Range, zoneId, (double)minX, (double)maxX, (double)minY, (double)maxY)) r.Items.Add(row.EntityId);
            r.Status = HotCode.Ok; r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            Db.BeginTransaction();
            try
            {
                if (!Damage(entityId, amount, r)) { Db.Rollback(); r.Clear(); r.Status = HotCode.RolledBack; return; }
                int hpAfter = r.V0, alive = r.V1;
                r.Status = HotCode.NotFound;
                Tick(entityId, statusInstanceId, r);
                if (r.Status == HotCode.NotFound) { Db.Rollback(); r.Clear(); r.Status = HotCode.RolledBack; return; }
                Db.Commit();
                r.V3 = r.Status; r.V2 = r.V0;
                r.Status = HotCode.Ok; r.V0 = hpAfter; r.V1 = alive;
            }
            catch
            {
                if (Db.IsInTransaction) Db.Rollback();
                throw;
            }
        }
    }
}
