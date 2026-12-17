using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>
    /// LiteDB × Relational V2 저장소 (StorageSchemaVersion 1). 모델 23종을 모델별 컬렉션에 행 하나당 평면 문서 하나로 저장한다.
    /// 쓰기는 Direct 연결·단일 트랜잭션·체크포인트, 읽기는 새 읽기 전용 Direct 연결로 실제 BSON을 역변환한다.
    /// </summary>
    public sealed class LiteDbRelationalV2FormatBuilder : IV2FormatBuilder
    {
        const int BatchSize = 1000;

        public V2StorageFormat Format => V2StorageFormat.LiteDB;
        public DataShape Shape => DataShape.Relational;

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            // 타입·키 변환을 먼저 끝내 표현할 수 없는 값은 파일을 만들기 전에 거부한다.
            var docs = LiteDbRelationalMapper.Tables.Select(t => (t.Name, LiteDbRelationalMapper.ToDocuments(data, t))).ToList();
            WriteCollections(header, docs, dbPath, ct, onBatch);
        }

        /// <summary>
        /// Direct 연결·단일 트랜잭션에서 헤더와 컬렉션을 순서대로 명시적 _id Insert하고 커밋·체크포인트한다 (LiteDB Relational·Sparse 공용).
        /// 빈 컬렉션은 만들지 않는다. 장비 컬렉션은 삽입 전에 uq_instance_id 유니크 인덱스를 만든다.
        /// </summary>
        internal static void WriteCollections(V2ArtifactHeader header, IEnumerable<(string Name, List<BsonDocument> Docs)> collections, string dbPath, CancellationToken ct, Action onBatch)
        {
            using (var db = new LiteDatabase(new ConnectionString { Filename = dbPath, Connection = ConnectionType.Direct }))
            {
                if (!db.BeginTrans()) throw new InvalidOperationException("LiteDB 트랜잭션 시작 실패");
                try
                {
                    db.GetCollection(DocumentMapper.ArtifactMetaCollection).Insert(DocumentMapper.HeaderDocument(header));
                    foreach (var (name, list) in collections)
                    {
                        if (list.Count == 0) continue;
                        var coll = db.GetCollection(name);
                        // SQLite UNIQUE(instance_id)와 같은 유일성. 삽입 전에 만들어 중복 장착을 삽입 시점에 거부한다.
                        if (name == LiteDbRelationalMapper.EquipmentCollection &&
                            !coll.EnsureIndex(LiteDbRelationalMapper.EquipmentIndexName, LiteDbRelationalMapper.EquipmentIndexExpression, unique: true))
                            throw new InvalidOperationException($"{name}: 유니크 인덱스 {LiteDbRelationalMapper.EquipmentIndexName} 생성 실패");
                        // 명시적 _id + Insert만 쓴다 (중복 키는 예외, Upsert·자동 ID 없음).
                        for (int i = 0; i < list.Count; i += BatchSize)
                        {
                            int inserted = coll.Insert(list.Skip(i).Take(BatchSize));
                            if (inserted != Math.Min(BatchSize, list.Count - i)) throw new InvalidOperationException($"{name}: 삽입 건수 불일치 ({inserted})");
                            ct.ThrowIfCancellationRequested();
                            onBatch?.Invoke();
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                    if (!db.Commit()) throw new InvalidOperationException("LiteDB 커밋 실패");
                }
                catch
                {
                    db.Rollback();
                    throw;
                }
                db.Checkpoint();
            }
        }

        public V2ReadBack Read(string dbPath)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("DB 파일 없음", dbPath);

            using (var db = new LiteDatabase(new ConnectionString { Filename = dbPath, Connection = ConnectionType.Direct, ReadOnly = true }))
            {
                var expected = new HashSet<string>(LiteDbRelationalMapper.AllCollections, StringComparer.Ordinal);
                var actual = db.GetCollectionNames().ToList();
                var unknown = actual.Where(n => !expected.Contains(n)).ToList();
                if (unknown.Count > 0) throw new FormatException($"허용 목록 밖 컬렉션: [{string.Join(", ", unknown)}]");
                var existing = new HashSet<string>(actual, StringComparer.Ordinal);

                var counts = new Dictionary<string, long>(StringComparer.Ordinal);
                var docs = new Dictionary<string, List<BsonDocument>>(StringComparer.Ordinal);
                foreach (var name in LiteDbRelationalMapper.AllCollections)
                {
                    // 엔진이 물리적으로 만들지 않은 빈 컬렉션은 0건. 활성 모델 누락은 공통 건수 대조에서 실패한다.
                    var list = existing.Contains(name) ? db.GetCollection(name).FindAll().ToList() : new List<BsonDocument>();
                    docs[name] = list;
                    counts[name] = list.Count;
                }
                VerifyIndexes(db, existing, counts);

                var header = ReadHeader(docs[DocumentMapper.ArtifactMetaCollection]);
                var complexity = SqliteV2FormatBuilder.ParseComplexity(header.Complexity);
                return new V2ReadBack
                {
                    Header = header,
                    Data = LiteDbRelationalMapper.FromDocuments(complexity, docs),
                    PhysicalCounts = counts,
                };
            }
        }

        internal static V2ArtifactHeader ReadHeader(IReadOnlyList<BsonDocument> documents)
        {
            var header = DocumentMapper.HeaderFromDocuments(documents);
            var unexpectedFields = documents[0].Keys.Except(DocumentMapper.HeaderDocument(header).Keys, StringComparer.Ordinal).ToArray();
            if (unexpectedFields.Length > 0)
                throw new FormatException($"{DocumentMapper.ArtifactMetaCollection}: 계약에 없는 필드 [{string.Join(", ", unexpectedFields)}]");
            return header;
        }

        /// <summary>$indexes 메타데이터: 각 컬렉션은 _id 인덱스만, 장비 문서가 있으면 instance_id 유니크 인덱스가 정확히 하나 있어야 한다.</summary>
        internal static void VerifyIndexes(LiteDatabase db, HashSet<string> existing, Dictionary<string, long> counts)
        {
            var indexes = db.GetCollection("$indexes").FindAll().ToList();
            foreach (var name in existing)
            {
                var own = indexes.Where(ix => ix["collection"].AsString == name).ToList();
                var id = own.Where(ix => ix["name"].AsString == "_id").ToList();
                if (id.Count != 1 || id[0]["expression"].AsString != "$._id" || !id[0]["unique"].AsBoolean)
                    throw new FormatException($"{name}: _id 유니크 인덱스 이상");

                var others = own.Where(ix => ix["name"].AsString != "_id").ToList();
                bool needsEquipmentIndex = name == LiteDbRelationalMapper.EquipmentCollection && counts[name] > 0;
                if (!needsEquipmentIndex)
                {
                    if (others.Count > 0) throw new FormatException($"{name}: 계약에 없는 인덱스 [{string.Join(", ", others.Select(ix => ix["name"].AsString))}]");
                    continue;
                }
                if (others.Count != 1 || others[0]["name"].AsString != LiteDbRelationalMapper.EquipmentIndexName ||
                    others[0]["expression"].AsString != LiteDbRelationalMapper.EquipmentIndexExpression || !others[0]["unique"].AsBoolean)
                    throw new FormatException($"{name}: 필수 유니크 인덱스 {LiteDbRelationalMapper.EquipmentIndexName}({LiteDbRelationalMapper.EquipmentIndexExpression}) 없음 또는 정의 불일치 " +
                        $"[{string.Join(", ", others.Select(ix => $"{ix["name"]}:{ix["expression"]}:{ix["unique"]}"))}]");
            }
        }

        /// <summary>행 구조가 같은 SQLite Relational과 같은 24개 물리 건수 (헤더 포함).</summary>
        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts counts) =>
            new SqliteV2FormatBuilder().ExpectedPhysicalCounts(counts);
    }
}
