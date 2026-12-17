using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LiteDB;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// SQLite × Document V2 저장소 (StorageSchemaVersion 1).
    /// Master는 모델별 테이블에 문서 한 행씩, Entity는 v2_entities에 JSON payload 한 행씩, WorldState와 헤더는 기존 SQLite 단일 행 테이블을 쓴다.
    /// </summary>
    public sealed class SqliteDocumentV2FormatBuilder : IV2FormatBuilder
    {
        public V2StorageFormat Format => V2StorageFormat.SQLite;
        public DataShape Shape => DataShape.Document;

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            // 매핑·JSON 직렬화를 먼저 끝내 표현할 수 없는 상태(고아 Runtime 행, 고립 surrogate 등)는 파일을 만들기 전에 거부한다.
            var rows = SqliteDocumentMapper.ToRows(DocumentMapper.ToDocuments(data));
            var world = RelationalMapper.ToRows(data, SqliteDocumentMapper.WorldTable).ToList();

            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create))
            {
                var mode = db.ExecuteScalar<string>("PRAGMA journal_mode = DELETE");
                if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException($"journal_mode 설정 실패: {mode}");
                SqliteDocumentMapper.ProbeJsonSupport(db);

                db.BeginTransaction();
                try
                {
                    foreach (var table in SqliteDocumentMapper.AllTables) db.Execute(table.Ddl);
                    SqliteV2FormatBuilder.Insert(db, RelationalMapper.ArtifactMeta, new[] { RelationalMapper.HeaderRow(header) }, ct, onBatch);
                    foreach (var table in SqliteDocumentMapper.DocumentTables)
                        SqliteV2FormatBuilder.Insert(db, table, rows[table.Name], ct, onBatch);
                    SqliteV2FormatBuilder.Insert(db, SqliteDocumentMapper.WorldTable, world, ct, onBatch);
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

        public V2ReadBack Read(string dbPath)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("DB 파일 없음", dbPath);

            using (var db = new SQLiteConnection(dbPath, SQLiteOpenFlags.ReadOnly))
            {
                var integrity = SqliteV2FormatBuilder.Query(db, "PRAGMA integrity_check");
                if (integrity.Count != 1 || !"ok".Equals(integrity[0][0] as string))
                    throw new FormatException("PRAGMA integrity_check 실패: " + string.Join("; ", integrity.Take(5).Select(r => r[0])));
                SqliteDocumentMapper.ProbeJsonSupport(db);
                SqliteDocumentMapper.VerifySchema(db);

                var header = RelationalMapper.HeaderFromRows(SqliteV2FormatBuilder.Query(db, RelationalMapper.ArtifactMeta.SelectSql));
                var complexity = SqliteV2FormatBuilder.ParseComplexity(header.Complexity);

                var counts = new Dictionary<string, long> { [RelationalMapper.ArtifactMetaTable] = 1 };
                var docs = new Dictionary<string, List<BsonDocument>>(StringComparer.Ordinal);
                foreach (var table in SqliteDocumentMapper.DocumentTables)
                {
                    string key = SqliteDocumentMapper.KeyColumn(table.Name);
                    // 저장 당시 CHECK를 우회한 행(제약 무시 갱신 등)도 읽을 때 같은 식으로 다시 거부한다.
                    long violations = (long)SqliteV2FormatBuilder.Query(db,
                        $"SELECT count(*) FROM {table.Name} WHERE NOT ({SqliteDocumentMapper.PayloadCheck(table.Name)})")[0][0];
                    if (violations > 0) throw new FormatException($"{table.Name}: JSON 유효성·_id CHECK 위반 {violations}행");

                    // 실제 TEXT 바이트를 엄격한 UTF-8로 해석하기 위해 BLOB으로 읽는다.
                    var raw = SqliteV2FormatBuilder.Query(db,
                        $"SELECT {key}, CAST({SqliteDocumentMapper.PayloadColumn} AS BLOB) FROM {table.Name} ORDER BY {key}");
                    docs[table.Name] = SqliteDocumentMapper.FromRows(table.Name, raw);
                    counts[table.Name] = raw.Count;
                }

                var worldRows = SqliteV2FormatBuilder.Query(db, SqliteDocumentMapper.WorldTable.SelectSql);
                counts[SqliteDocumentMapper.WorldTable.Name] = worldRows.Count;
                docs[DocumentMapper.WorldCollection] = new List<BsonDocument> { SqliteDocumentMapper.WorldDocument(worldRows) };

                return new V2ReadBack
                {
                    Header = header,
                    Data = DocumentMapper.FromDocuments(complexity, docs),
                    PhysicalCounts = counts,
                };
            }
        }

        /// <summary>문서 단위 물리 건수는 LiteDB Document와 같은 15개 이름·기준을 쓴다.</summary>
        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts counts) =>
            new LiteDbV2FormatBuilder().ExpectedPhysicalCounts(counts);
    }
}
