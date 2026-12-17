using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// SQLite × Sparse V2 저장소 (StorageSchemaVersion 1).
    /// 헤더와 기본 22개 모델은 Relational 테이블 정의를 그대로 쓰고, C3 가변 속성만 Typed EAV(v2_entity_attribute)에 한 키 한 행으로 둔다.
    /// 쓰기·읽기 모두 SparseMapper를 거치며, 문자열은 UTF-8 바이트 길이 그대로 바인딩·엄격 디코딩한다.
    /// </summary>
    public sealed class SqliteSparseV2FormatBuilder : IV2FormatBuilder
    {
        public V2StorageFormat Format => V2StorageFormat.SQLite;
        public DataShape Shape => DataShape.Sparse;

        /// <summary>Typed EAV: 태그 0/1/2/3에 따라 int/real/text/bool 중 한 열만 채우고 나머지는 SQL NULL.</summary>
        static readonly RelationalTable AttributeTable = new RelationalTable(SparseMapper.AttributeTable,
            new[] { "entity_id", "attribute_id", "value_type", "int_value", "real_value", "text_value", "bool_value" },
            "entity_id, attribute_id",
            @"CREATE TABLE v2_entity_attribute (
    entity_id    INTEGER NOT NULL CHECK (entity_id BETWEEN 1 AND 2147483647),
    attribute_id INTEGER NOT NULL CHECK (attribute_id BETWEEN 1 AND 2147483647),
    value_type   INTEGER NOT NULL CHECK (value_type IN (0, 1, 2, 3)),
    int_value    INTEGER,
    real_value   REAL,
    text_value   TEXT,
    bool_value   INTEGER,
    PRIMARY KEY (entity_id, attribute_id),
    FOREIGN KEY (entity_id) REFERENCES v2_entity_state (entity_id),
    CHECK (
        (value_type = 0 AND int_value IS NOT NULL AND real_value IS NULL AND text_value IS NULL AND bool_value IS NULL)
        OR (value_type = 1 AND int_value IS NULL AND real_value IS NOT NULL
            AND real_value BETWEEN -1.7976931348623157e308 AND 1.7976931348623157e308
            AND text_value IS NULL AND bool_value IS NULL)
        OR (value_type = 2 AND int_value IS NULL AND real_value IS NULL AND text_value IS NOT NULL AND bool_value IS NULL)
        OR (value_type = 3 AND int_value IS NULL AND real_value IS NULL AND text_value IS NULL
            AND bool_value IS NOT NULL AND bool_value IN (0, 1))
    )
) STRICT");

        // DDL과 열 순서를 재사용하고, 헤더와 기본 테이블의 변경 가능한 열 배열은 분리한다.
        static readonly RelationalTable ArtifactMeta = CopyDefinition(RelationalMapper.ArtifactMeta);
        static readonly RelationalTable[] BaseTables = SparseMapper.BaseTableNames
            .Select(name => CopyDefinition(RelationalMapper.DataTables.Single(table => table.Name == name)))
            .ToArray();

        /// <summary>버전 1에 허용하는 스키마: 헤더 + 기본 22개 + EAV, 쓰기 순서와 같다.</summary>
        static readonly RelationalTable[] AllTables = new[] { ArtifactMeta }.Concat(BaseTables).Append(AttributeTable).ToArray();

        static RelationalTable CopyDefinition(RelationalTable table) =>
            new RelationalTable(table.Name, (string[])table.Columns.Clone(), table.OrderBy, table.Ddl);

        // ---------------- 쓰기 ----------------

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            // 원본 상태·가변 값 검증을 파일 생성 전에 끝낸다.
            var sparse = SparseMapper.ToSparse(data);
            var attributes = AttributeRows(sparse).ToList();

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
                    foreach (var table in AllTables) db.Execute(table.Ddl);
                    SqliteV2FormatBuilder.Insert(db, ArtifactMeta, new[] { RelationalMapper.HeaderRow(header) }, ct, onBatch, exactText: true);
                    foreach (var table in BaseTables)
                        SqliteV2FormatBuilder.Insert(db, table, sparse.Rows[table.Name], ct, onBatch, exactText: true);
                    SqliteV2FormatBuilder.Insert(db, AttributeTable, attributes, ct, onBatch, exactText: true);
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

        /// <summary>활성 값 하나만 해당 열에 두고 나머지 세 열은 null(SQL NULL)로 둔다. 키 순서로 정렬해 쓴다.</summary>
        static IEnumerable<object[]> AttributeRows(SparseDataSet sparse)
        {
            foreach (var owner in sparse.Attributes.OrderBy(o => o.Key))
            foreach (var attr in owner.Value.OrderBy(a => a.Key))
            {
                var v = attr.Value;
                string ctx = $"{SparseMapper.AttributeTable}[Entity {owner.Key}, Attribute {attr.Key}]";
                if (v?.Value == null) throw new InvalidOperationException($"{ctx}: 활성 값이 null");
                var row = new object[] { (long)owner.Key, (long)attr.Key, (long)(int)v.ValueType, null, null, null, null };
                switch (v.ValueType)
                {
                    case AttributeValueType.Integer: row[3] = (long)v.Value; break;
                    case AttributeValueType.Real: row[4] = (double)v.Value; break;
                    case AttributeValueType.Text: row[5] = (string)v.Value; break;
                    case AttributeValueType.Boolean: row[6] = (bool)v.Value ? 1L : 0L; break;
                    default: throw new InvalidOperationException($"{ctx}: 정의되지 않은 타입 태그 {(int)v.ValueType}");
                }
                yield return row;
            }
        }

        // ---------------- 읽기 ----------------

        public V2ReadBack Read(string dbPath)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("DB 파일 없음", dbPath);

            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly))
            {
                var integrity = SqliteV2FormatBuilder.Query(db, "PRAGMA integrity_check");
                if (integrity.Count != 1 || !"ok".Equals(integrity[0][0] as string))
                    throw new FormatException("PRAGMA integrity_check 실패: " + string.Join("; ", integrity.Take(5).Select(r => r[0])));
                VerifySchema(db);
                var fk = SqliteV2FormatBuilder.Query(db, "PRAGMA foreign_key_check");
                if (fk.Count > 0)
                    throw new FormatException($"PRAGMA foreign_key_check 위반 {fk.Count}건: " + string.Join("; ", fk.Take(5).Select(r => string.Join(",", r))));

                var header = RelationalMapper.HeaderFromRows(SqliteV2FormatBuilder.Query(db, ArtifactMeta.SelectSql, exactText: true));
                var sparse = new SparseDataSet { Complexity = SqliteV2FormatBuilder.ParseComplexity(header.Complexity) };
                var counts = new Dictionary<string, long> { [RelationalMapper.ArtifactMetaTable] = 1 };

                foreach (var table in BaseTables)
                {
                    var rows = SqliteV2FormatBuilder.Query(db, table.SelectSql, exactText: true);
                    for (int r = 0; r < rows.Count; r++)
                    for (int i = 0; i < rows[r].Length; i++)
                        if (rows[r][i] is long v)
                            rows[r][i] = SparseMapper.FromSqliteInteger(table.Columns[i], v, $"{table.Name}[{r}].{table.Columns[i]}");
                    sparse.Rows[table.Name] = rows;
                    counts[table.Name] = rows.Count;
                }

                var eav = SqliteV2FormatBuilder.Query(db, AttributeTable.SelectSql, exactText: true);
                foreach (var row in eav) AddAttribute(sparse, row);
                counts[AttributeTable.Name] = eav.Count;

                return new V2ReadBack
                {
                    Header = header,
                    Data = SparseMapper.FromSparse(sparse),
                    PhysicalCounts = counts,
                };
            }
        }

        /// <summary>
        /// 실제 저장 클래스로 EAV 한 행을 검사해 Sparse 값으로 만든다. 활성 열 하나만 값이 있고 나머지 세 열은 SQL NULL이어야 한다.
        /// 제약을 우회해 기록된 행도 여기서 다시 거부한다.
        /// </summary>
        static void AddAttribute(SparseDataSet sparse, object[] row)
        {
            string ctx = $"{SparseMapper.AttributeTable}[Entity {row[0] ?? "null"}, Attribute {row[1] ?? "null"}]";
            int Id(object v, string col) =>
                v is long n && n >= 1 && n <= int.MaxValue ? (int)n : throw new FormatException($"{ctx}.{col}: 양수 Int32 INTEGER가 아님 ({v ?? "null"})");
            int entityId = Id(row[0], "entity_id"), attributeId = Id(row[1], "attribute_id");
            if (!(row[2] is long tag) || tag < 0 || tag > 3) throw new FormatException($"{ctx}.value_type: 정의되지 않은 태그 ({row[2] ?? "null"})");

            int active = 3 + (int)tag; // int_value, real_value, text_value, bool_value
            for (int i = 3; i < 7; i++)
            {
                if (i == active && row[i] == null) throw new FormatException($"{ctx}.{AttributeTable.Columns[i]}: 활성 값이 NULL");
                if (i != active && row[i] != null) throw new FormatException($"{ctx}.{AttributeTable.Columns[i]}: 비활성 열이 NULL이 아님 ({row[i]})");
            }

            object value = row[active];
            FormatException Wrong() => new FormatException($"{ctx}.{AttributeTable.Columns[active]}: 저장 타입 {value.GetType().Name}이 태그 {tag}와 다름");
            SparseAttributeValue result;
            switch ((AttributeValueType)tag)
            {
                case AttributeValueType.Integer: result = value is long l ? SparseAttributeValue.Integer(l) : throw Wrong(); break;
                case AttributeValueType.Real:
                    if (!(value is double d)) throw Wrong();
                    if (!double.IsFinite(d)) throw new FormatException($"{ctx}.real_value: 유한한 실수가 아님 ({d})");
                    result = SparseAttributeValue.Real(d);
                    break;
                case AttributeValueType.Text: result = value is string s ? SparseAttributeValue.Text(s) : throw Wrong(); break;
                default:
                    if (!(value is long b)) throw Wrong();
                    if (b != 0 && b != 1) throw new FormatException($"{ctx}.bool_value: {b} (0/1이어야 함)");
                    result = SparseAttributeValue.Boolean(b == 1);
                    break;
            }

            if (!sparse.Attributes.TryGetValue(entityId, out var owned))
                sparse.Attributes.Add(entityId, owned = new Dictionary<int, SparseAttributeValue>());
            if (owned.ContainsKey(attributeId)) throw new FormatException($"{ctx}: 중복 속성 키");
            owned.Add(attributeId, result);
        }

        /// <summary>
        /// sqlite_master를 쓰기와 같은 기대 DDL과 비교한다. 열 선언형·nullability·PK/FK/UNIQUE·STRICT·CHECK 중 하나라도 빠지면 거부한다.
        /// PK/UNIQUE가 만드는 내부 인덱스(sqlite_autoindex_*, sql NULL)만 추가로 허용한다.
        /// </summary>
        static void VerifySchema(SQLiteConnection db)
        {
            var expected = AllTables.ToDictionary(t => t.Name, t => Normalize(t.Ddl), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in SqliteV2FormatBuilder.Query(db, "SELECT type, name, sql FROM sqlite_master", exactText: true))
            {
                string type = row[0] as string, name = row[1] as string, sql = row[2] as string;
                if (type == "index" && name != null && name.StartsWith("sqlite_autoindex_", StringComparison.Ordinal) && sql == null) continue;
                if (type != "table" || name == null || !expected.TryGetValue(name, out var ddl))
                    throw new FormatException($"예상 밖 스키마 객체: {type} {name}");
                if (Normalize(sql) != ddl) throw new FormatException($"{name}: 테이블 정의가 StorageSchemaVersion 1과 다름 (열·키·STRICT·CHECK)");
                seen.Add(name);
            }
            var missing = expected.Keys.Where(n => !seen.Contains(n)).ToList();
            if (missing.Count > 0) throw new FormatException($"테이블 누락: [{string.Join(", ", missing)}]");
        }

        static string Normalize(string sql) => sql?.Replace("\r\n", "\n");

        /// <summary>테이블 이름·기준은 SQLite Relational과 같다: 헤더 1, 기본 22개 = 모델별 논리 건수, EAV = EntityAttribute.</summary>
        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts counts) =>
            new SqliteV2FormatBuilder().ExpectedPhysicalCounts(counts);
    }
}
