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
    /// LiteDB × Document V2 저장소. 데이터와 헤더를 한 트랜잭션으로 쓰고 체크포인트 후 닫는다.
    /// 읽기는 새 읽기 전용 Direct 연결로 실제 문서를 역변환한다.
    /// </summary>
    public sealed class LiteDbV2FormatBuilder : IV2FormatBuilder
    {
        const int BatchSize = 1000;

        public V2StorageFormat Format => V2StorageFormat.LiteDB;
        public DataShape Shape => DataShape.Document;

        public void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (header == null) throw new ArgumentNullException(nameof(header));
            if (File.Exists(dbPath)) throw new IOException($"기존 파일을 덮어쓰지 않음: {dbPath}");

            // 매핑을 먼저 끝내 표현 불가능한 상태(고아 Runtime 행 등)는 파일을 쓰기 전에 거부한다.
            var documents = DocumentMapper.ToDocuments(data);

            using (var db = new LiteDatabase(new ConnectionString { Filename = dbPath, Connection = ConnectionType.Direct }))
            {
                if (!db.BeginTrans()) throw new InvalidOperationException("LiteDB 트랜잭션 시작 실패");
                try
                {
                    db.GetCollection(DocumentMapper.ArtifactMetaCollection).Insert(DocumentMapper.HeaderDocument(header));
                    foreach (var name in DocumentMapper.AllCollections)
                    {
                        if (!documents.TryGetValue(name, out var docs) || docs.Count == 0) continue;
                        var coll = db.GetCollection(name);
                        for (int i = 0; i < docs.Count; i += BatchSize)
                        {
                            coll.Insert(docs.Skip(i).Take(BatchSize));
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
                var expected = new HashSet<string>(DocumentMapper.AllCollections, StringComparer.OrdinalIgnoreCase);
                var actual = db.GetCollectionNames().ToList();
                var unknown = actual.Where(n => !expected.Contains(n)).ToList();
                if (unknown.Count > 0) throw new FormatException($"알 수 없는 컬렉션: [{string.Join(", ", unknown)}]");
                var existing = new HashSet<string>(actual, StringComparer.OrdinalIgnoreCase);

                var counts = new Dictionary<string, long>();
                var docs = new Dictionary<string, List<BsonDocument>>();
                foreach (var name in DocumentMapper.AllCollections)
                {
                    // 엔진이 물리적으로 만들지 않은 빈 컬렉션은 0건으로 기록한다.
                    var list = existing.Contains(name) ? db.GetCollection(name).FindAll().ToList() : new List<BsonDocument>();
                    docs[name] = list;
                    counts[name] = list.Count;
                }

                var header = DocumentMapper.HeaderFromDocuments(docs[DocumentMapper.ArtifactMetaCollection]);
                var complexity = SqliteV2FormatBuilder.ParseComplexity(header.Complexity);
                return new V2ReadBack
                {
                    Header = header,
                    Data = DocumentMapper.FromDocuments(complexity, docs),
                    PhysicalCounts = counts,
                };
            }
        }

        public Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts c) => new Dictionary<string, long>
        {
            [DocumentMapper.ArtifactMetaCollection] = 1,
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
            [DocumentMapper.EntitiesCollection] = c.EntityState,
            [DocumentMapper.WorldCollection] = c.WorldState,
        };
    }
}
