using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SQLite;
using SQLitePCL;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// SQLite × Relational V2 저장소. sqlite-net 연결과 같은 핸들의 준비된 문장으로 쓰고 읽는다.
    /// 생성된 파일 하나를 Native(SqliteNativeConnection)와 ORM(sqlite-net)이 공유한다.
    /// </summary>
    public sealed class SqliteV2FormatBuilder : IV2FormatBuilder
    {
        const int BatchSize = 2000;

        // 작성 DDL을 기준으로 한 번만 기대 키를 구해 DDL과 검증 정의가 따로 변하지 않게 한다.
        static readonly Lazy<Dictionary<string, (string[] PrimaryKey, string[] ForeignKeys)>> ExpectedKeys =
            new Lazy<Dictionary<string, (string[] PrimaryKey, string[] ForeignKeys)>>(ReadExpectedKeys);

        public V2StorageFormat Format => V2StorageFormat.SQLite;
        public DataShape Shape => DataShape.Relational;

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
            {
                // FK는 트랜잭션 밖에서만 켤 수 있다.
                db.Execute("PRAGMA foreign_keys = ON");
                if (db.ExecuteScalar<long>("PRAGMA foreign_keys") != 1) throw new InvalidOperationException("PRAGMA foreign_keys 활성화 실패");
                var mode = db.ExecuteScalar<string>("PRAGMA journal_mode = DELETE");
                if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"journal_mode 설정 실패: {mode}");

                db.BeginTransaction();
                try
                {
                    foreach (var table in RelationalMapper.AllTables) db.Execute(table.Ddl);
                    Insert(db, RelationalMapper.ArtifactMeta, new[] { RelationalMapper.HeaderRow(header) }, ct, onBatch);
                    foreach (var table in RelationalMapper.DataTables)
                        Insert(db, table, RelationalMapper.ToRows(data, table), ct, onBatch);
                    ct.ThrowIfCancellationRequested();
                    db.Commit();
                }
                catch
                {
                    if (db.IsInTransaction) db.Rollback();
                    throw;
                }
            }
        }

        internal static void Insert(SQLiteConnection db, RelationalTable table, IEnumerable<object[]> rows, CancellationToken ct, Action onBatch, bool exactText = false)
        {
            var handle = db.Handle;
            Check(db, raw.sqlite3_prepare_v2(handle, table.InsertSql, out sqlite3_stmt stmt), $"prepare {table.Name}");
            try
            {
                int n = 0;
                foreach (var row in rows)
                {
                    if (row.Length != table.Columns.Length) throw new InvalidOperationException($"{table.Name}: 행 값 {row.Length}개 ≠ 컬럼 {table.Columns.Length}개");
                    for (int i = 0; i < row.Length; i++) Bind(db, stmt, i + 1, row[i], table, i, exactText);
                    int rc = raw.sqlite3_step(stmt);
                    if (rc != raw.SQLITE_DONE)
                        throw new InvalidOperationException($"{table.Name} 삽입 실패 (rc={rc}, ext={raw.sqlite3_extended_errcode(handle)}): {raw.sqlite3_errmsg(handle).utf8_to_string()}");
                    raw.sqlite3_reset(stmt);
                    raw.sqlite3_clear_bindings(stmt);
                    if (++n % BatchSize == 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        onBatch?.Invoke();
                    }
                }
                ct.ThrowIfCancellationRequested();
                onBatch?.Invoke();
            }
            finally
            {
                raw.sqlite3_finalize(stmt);
            }
        }

        static void Bind(SQLiteConnection db, sqlite3_stmt stmt, int index, object value, RelationalTable table, int column, bool exactText)
        {
            int rc;
            switch (value)
            {
                case null: rc = raw.sqlite3_bind_null(stmt, index); break;
                case int v: rc = raw.sqlite3_bind_int64(stmt, index, v); break;
                case long v: rc = raw.sqlite3_bind_int64(stmt, index, v); break;
                case bool v: rc = raw.sqlite3_bind_int64(stmt, index, v ? 1 : 0); break;
                case double v: rc = raw.sqlite3_bind_double(stmt, index, v); break;
                // exactText: UTF-8 바이트 길이를 넘겨 내장 U+0000에서 잘리지 않게 한다. 빈 span은 NULL 포인터가 되므로 빈 문자열은 기존 경로로 묶는다.
                case string v when exactText && v.Length > 0: rc = raw.sqlite3_bind_text(stmt, index, new ReadOnlySpan<byte>(StrictUtf8.GetBytes(v))); break;
                case string v: rc = raw.sqlite3_bind_text(stmt, index, v); break;
                case byte[] v: rc = raw.sqlite3_bind_blob(stmt, index, v); break;
                default: throw new InvalidOperationException($"{table.Name}.{table.Columns[column]}: 지원하지 않는 값 타입 {value.GetType().Name}");
            }
            Check(db, rc, $"bind {table.Name}.{table.Columns[column]}");
        }

        static void Check(SQLiteConnection db, int rc, string what)
        {
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"{what} 실패 (rc={rc}): {raw.sqlite3_errmsg(db.Handle).utf8_to_string()}");
        }

        // ---------------- 읽기 ----------------

        public V2ReadBack Read(string dbPath)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("DB 파일 없음", dbPath);

            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly))
            {
                var integrity = Query(db, "PRAGMA integrity_check");
                if (integrity.Count != 1 || !"ok".Equals(integrity[0][0] as string))
                    throw new FormatException("PRAGMA integrity_check 실패: " + string.Join("; ", integrity.Select(r => r[0])));

                VerifySchema(db);
                var fk = Query(db, "PRAGMA foreign_key_check");
                if (fk.Count > 0)
                    throw new FormatException($"PRAGMA foreign_key_check 위반 {fk.Count}건: " + string.Join("; ", fk.Take(5).Select(r => string.Join(",", r))));

                var header = RelationalMapper.HeaderFromRows(Query(db, RelationalMapper.ArtifactMeta.SelectSql));
                var complexity = ParseComplexity(header.Complexity);

                var counts = new Dictionary<string, long> { [RelationalMapper.ArtifactMetaTable] = 1 };
                var rows = new Dictionary<string, List<object[]>>();
                foreach (var table in RelationalMapper.DataTables)
                {
                    var list = Query(db, table.SelectSql);
                    rows[table.Name] = list;
                    counts[table.Name] = list.Count;
                }

                return new V2ReadBack
                {
                    Header = header,
                    Data = RelationalMapper.FromRows(complexity, rows),
                    PhysicalCounts = counts,
                };
            }
        }

        static void VerifySchema(SQLiteConnection db)
        {
            var tables = Query(db, "SELECT name, type, strict FROM pragma_table_list WHERE schema = 'main' AND type <> 'view' AND name NOT GLOB 'sqlite_*'")
                .ToDictionary(row => (string)row[0], row => (Type: (string)row[1], Strict: (long)row[2]), StringComparer.Ordinal);
            var expected = ExpectedKeys.Value;
            if (tables.Count != expected.Count || !expected.Keys.All(tables.ContainsKey))
                throw new FormatException($"테이블 구성 불일치: [{string.Join(", ", tables.Keys)}]");

            foreach (var pair in expected)
            {
                string table = pair.Key;
                var actualTable = tables[table];
                if (actualTable.Type != "table" || actualTable.Strict != 1)
                    throw new FormatException($"{table}: STRICT 테이블 필요");

                var actualKeys = ReadKeys(db, table);
                if (!actualKeys.PrimaryKey.SequenceEqual(pair.Value.PrimaryKey))
                    throw new FormatException($"{table}: PK 불일치");
                if (!actualKeys.ForeignKeys.SequenceEqual(pair.Value.ForeignKeys))
                    throw new FormatException($"{table}: FK 불일치");
            }
        }

        static Dictionary<string, (string[] PrimaryKey, string[] ForeignKeys)> ReadExpectedKeys()
        {
            using (var db = new SQLiteConnection(":memory:"))
            {
                foreach (var table in RelationalMapper.AllTables) db.Execute(table.Ddl);
                return RelationalMapper.AllTables.ToDictionary(table => table.Name, table => ReadKeys(db, table.Name), StringComparer.Ordinal);
            }
        }

        static (string[] PrimaryKey, string[] ForeignKeys) ReadKeys(SQLiteConnection db, string table)
        {
            var primaryKey = Query(db, "SELECT name FROM pragma_table_info(?) WHERE pk > 0 ORDER BY pk", table)
                .Select(row => (string)row[0]).ToArray();
            // FK 선언 순서는 무관하되, 각 복합 FK 안의 컬럼 순서는 보존한다.
            var foreignKeys = Query(db, @"SELECT id, ""table"", ""from"", ""to"", on_update, on_delete, ""match""
                FROM pragma_foreign_key_list(?) ORDER BY id, seq", table)
                .GroupBy(row => (long)row[0])
                .Select(fk => string.Concat(fk.SelectMany(row => row.Skip(1)).Select(value =>
                    value is string field ? $"{field.Length}:{field}" : "-1:")))
                .OrderBy(fk => fk, StringComparer.Ordinal).ToArray();
            return (primaryKey, foreignKeys);
        }

        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts c) => new Dictionary<string, long>
        {
            [RelationalMapper.ArtifactMetaTable] = 1,
            ["v2_character_definition"] = c.CharacterDefinition,
            ["v2_item_definition"] = c.ItemDefinition,
            ["v2_zone_definition"] = c.ZoneDefinition,
            ["v2_item_tag"] = c.ItemTag,
            ["v2_status_definition"] = c.StatusDefinition,
            ["v2_effect_definition"] = c.EffectDefinition,
            ["v2_item_effect_link"] = c.ItemEffectLink,
            ["v2_skill_definition"] = c.SkillDefinition,
            ["v2_skill_effect_link"] = c.SkillEffectLink,
            ["v2_quest_definition"] = c.QuestDefinition,
            ["v2_quest_reward"] = c.QuestReward,
            ["v2_loot_table_entry"] = c.LootTableEntry,
            ["v2_entity_state"] = c.EntityState,
            ["v2_transform_state"] = c.TransformState,
            ["v2_world_state"] = c.WorldState,
            ["v2_inventory_entry"] = c.InventoryEntry,
            ["v2_status_instance"] = c.StatusInstance,
            ["v2_equipment_state"] = c.EquipmentState,
            ["v2_skill_state"] = c.SkillState,
            ["v2_quest_state"] = c.QuestState,
            ["v2_entity_relation"] = c.EntityRelation,
            ["v2_party_member"] = c.PartyMember,
            ["v2_entity_attribute"] = c.EntityAttribute,
        };

        /// <summary>SQLite 저장 클래스 그대로 읽는다: INTEGER→long, REAL→double, TEXT→string, BLOB→byte[], NULL→null.</summary>
        internal static List<object[]> Query(SQLiteConnection db, string sql, string parameter = null, bool exactText = false)
        {
            var handle = db.Handle;
            Check(db, raw.sqlite3_prepare_v2(handle, sql, out sqlite3_stmt stmt), "prepare query");
            var result = new List<object[]>();
            try
            {
                if (parameter != null) Check(db, raw.sqlite3_bind_text(stmt, 1, parameter), "bind query parameter");
                int columns = raw.sqlite3_column_count(stmt);
                int rc;
                while ((rc = raw.sqlite3_step(stmt)) == raw.SQLITE_ROW)
                {
                    var row = new object[columns];
                    for (int i = 0; i < columns; i++)
                    {
                        switch (raw.sqlite3_column_type(stmt, i))
                        {
                            case raw.SQLITE_INTEGER: row[i] = raw.sqlite3_column_int64(stmt, i); break;
                            case raw.SQLITE_FLOAT: row[i] = raw.sqlite3_column_double(stmt, i); break;
                            case raw.SQLITE_TEXT: row[i] = exactText ? DecodeText(raw.sqlite3_column_blob(stmt, i).ToArray(), sql, i) : raw.sqlite3_column_text(stmt, i).utf8_to_string(); break;
                            case raw.SQLITE_BLOB: row[i] = raw.sqlite3_column_blob(stmt, i).ToArray(); break;
                            default: row[i] = null; break;
                        }
                    }
                    result.Add(row);
                }
                if (rc != raw.SQLITE_DONE) throw new FormatException($"쿼리 실패 (rc={rc}): {raw.sqlite3_errmsg(handle).utf8_to_string()} — {sql}");
            }
            finally
            {
                raw.sqlite3_finalize(stmt);
            }
            return result;
        }

        static readonly System.Text.UTF8Encoding StrictUtf8 = new System.Text.UTF8Encoding(false, true);

        /// <summary>TEXT 값을 길이 그대로 엄격한 UTF-8로 해석한다 (잘못된 바이트를 U+FFFD로 바꾸지 않음).</summary>
        static string DecodeText(byte[] utf8, string sql, int column)
        {
            try { return StrictUtf8.GetString(utf8); }
            catch (System.Text.DecoderFallbackException ex) { throw new FormatException($"TEXT 열 {column}이 올바른 UTF-8이 아님 — {sql}", ex); }
        }

        internal static DataComplexity ParseComplexity(string name)
        {
            if (name == null || !Enum.GetNames(typeof(DataComplexity)).Contains(name)) throw new FormatException($"헤더 Complexity '{name}' 해석 불가");
            return (DataComplexity)Enum.Parse(typeof(DataComplexity), name);
        }
    }
}
