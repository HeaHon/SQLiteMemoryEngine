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
    /// LiteDB × Sparse V2 저장소 (StorageSchemaVersion 1). 헤더 + 기본 22개 모델을 LiteDB Relational과 같은 평면 컬렉션에 두고,
    /// 가변 속성은 v2_entity_state 문서의 attributes 하위 Document에 둔다.
    /// 쓰기·인덱스·헤더 검사는 LiteDB Relational 경로를 공유하고, 읽기는 새 읽기 전용 Direct 연결에서 실제 BSON으로 복원한다.
    /// </summary>
    public sealed class LiteDbSparseV2FormatBuilder : IV2FormatBuilder
    {
        public V2StorageFormat Format => V2StorageFormat.LiteDB;
        public DataShape Shape => DataShape.Sparse;

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            // 원본·가변 값 검증과 BSON 변환을 파일 생성 전에 끝낸다.
            var docs = LiteDbSparseMapper.ToDocuments(data);
            LiteDbRelationalV2FormatBuilder.WriteCollections(header, docs, dbPath, ct, onBatch);
        }

        public V2ReadBack Read(string dbPath)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("DB 파일 없음", dbPath);

            // 같은 DB 파일을 원시 검증부터 역변환까지 쓰기 금지 상태로 유지한다.
            using var file = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            string logPath = Path.Combine(Path.GetDirectoryName(dbPath) ?? "", Path.GetFileNameWithoutExtension(dbPath) + "-log" + Path.GetExtension(dbPath));
            if (File.Exists(logPath)) throw new FormatException("LiteDB Sparse는 체크포인트가 끝난 DB 파일이 필요함");
            LiteDbSparseFileValidation.CheckBsonKeys(file);

            using (var db = new LiteDatabase(new ConnectionString { Filename = dbPath, Connection = ConnectionType.Direct, ReadOnly = true }))
            {
                // v2_entity_attribute와 다른 Shape의 컬렉션은 허용 목록에 없으므로 거부된다.
                var expected = new HashSet<string>(LiteDbSparseMapper.AllCollections, StringComparer.Ordinal);
                var actual = db.GetCollectionNames().ToList();
                var unknown = actual.Where(n => !expected.Contains(n)).ToList();
                if (unknown.Count > 0) throw new FormatException($"허용 목록 밖 컬렉션: [{string.Join(", ", unknown)}]");
                var existing = new HashSet<string>(actual, StringComparer.Ordinal);

                var counts = new Dictionary<string, long>(StringComparer.Ordinal);
                var docs = new Dictionary<string, List<BsonDocument>>(StringComparer.Ordinal);
                foreach (var name in LiteDbSparseMapper.AllCollections)
                {
                    // 엔진이 만들지 않은 빈 컬렉션은 0건. 활성 모델 누락은 공통 건수 대조에서 실패한다.
                    var list = existing.Contains(name) ? db.GetCollection(name).FindAll().ToList() : new List<BsonDocument>();
                    docs[name] = list;
                    counts[name] = list.Count;
                }
                LiteDbRelationalV2FormatBuilder.VerifyIndexes(db, existing, counts);

                var header = LiteDbRelationalV2FormatBuilder.ReadHeader(docs[DocumentMapper.ArtifactMetaCollection]);
                var complexity = SqliteV2FormatBuilder.ParseComplexity(header.Complexity);
                return new V2ReadBack
                {
                    Header = header,
                    Data = LiteDbSparseMapper.FromDocuments(complexity, docs),
                    PhysicalCounts = counts,
                };
            }
        }

        /// <summary>헤더 + 기본 22개 문서 수 (23개 키). EntityAttribute는 Entity 문서 안에 있으므로 논리 건수에만 포함한다.</summary>
        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts counts)
        {
            var expected = new SqliteV2FormatBuilder().ExpectedPhysicalCounts(counts);
            expected.Remove(SparseMapper.AttributeTable);
            return expected;
        }
    }
}
