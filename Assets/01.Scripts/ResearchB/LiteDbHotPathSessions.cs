using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using LiteDB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>
    /// LiteDB 공통: 발행 파일 바이트를 확장 가능한 MemoryStream에 복사하고, 로그도 별도 MemoryStream에 둔다.
    /// 연산은 실제 컬렉션의 BSON 문서에서 실행하며 Canonical 객체에 위임하지 않는다.
    /// </summary>
    public abstract partial class LiteDbSessionBase : HotPathSession, IColdStore
    {
        protected const string ZoneIndexName = "p4_ix_zone";

        readonly MemoryStream data, log;
        protected readonly LiteDatabase Db;
        readonly DataShape shape;
        readonly IV2FormatBuilder builder;
        protected readonly ILiteCollection<BsonDocument> Items, Links, Effects;

        public override string Engine => "LiteDB";
        public override string Shape => shape.ToString();

        protected LiteDbSessionBase(string dbPath, DataShape shape, string indexedCollection, string zoneExpression)
        {
            if (!File.Exists(dbPath)) throw new FileNotFoundException("LiteDB 원본 없음", dbPath);
            this.shape = shape;
            builder = shape == DataShape.Relational ? new LiteDbRelationalV2FormatBuilder() : shape == DataShape.Document ? (IV2FormatBuilder)new LiteDbV2FormatBuilder() : new LiteDbSparseV2FormatBuilder();

            long t = Stopwatch.GetTimestamp();
            data = new MemoryStream();
            using (var file = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                file.CopyTo(data);
            data.Position = 0;
            log = new MemoryStream();
            Db = new LiteDatabase(data, null, log);
            Complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity), Db.GetCollection(DocumentMapper.ArtifactMetaCollection).FindById(1)["complexity"].AsString);
            HydrationMs = Ms(t);

            t = Stopwatch.GetTimestamp();
            Items = Db.GetCollection("v2_item_definition");
            Links = Db.GetCollection("v2_item_effect_link");
            Effects = Db.GetCollection("v2_effect_definition");
            if (!Db.GetCollection(indexedCollection).EnsureIndex(ZoneIndexName, zoneExpression, false) && !HasIndex(indexedCollection))
                throw new InvalidOperationException($"{indexedCollection}: 보조 인덱스 {ZoneIndexName} 생성 실패");
            IndexedCollection = indexedCollection;
            PrepareMs = Ms(t);
        }

        readonly string IndexedCollection;

        /// <summary>측정 밖 검증용: Range 대상 컬렉션의 실제 보조 인덱스 정의.</summary>
        public List<string> InspectRangeIndexes()
        {
            var definitions = new List<string>();
            foreach (var ix in Db.GetCollection("$indexes").FindAll())
                if (ix["collection"].AsString == IndexedCollection && ix["name"].AsString != "_id")
                    definitions.Add($"{ix["name"].AsString}:{ix["expression"].AsString}:{ix["unique"].AsBoolean}");
            return definitions;
        }

        bool HasIndex(string collection)
        {
            foreach (var ix in Db.GetCollection("$indexes").FindAll())
                if (ix["collection"].AsString == collection && ix["name"].AsString == ZoneIndexName) return true;
            return false;
        }

        protected static void Damage(BsonDocument stats, string hpField, string aliveField, int amount, HotResult r)
        {
            long left = (long)stats[hpField].AsInt32 - amount;
            int hp = left > 0 ? (int)left : 0;
            stats[hpField] = hp;
            stats[aliveField] = left > 0;
            r.V0 = hp; r.V1 = left > 0 ? 1 : 0;
        }

        /// <summary>같은 아이템의 링크 문서는 _id = D10(ItemId) + D10(EffectId)이므로 _id 범위 스캔이 EffectId 순서다.</summary>
        protected void AppendEffects(int itemId, HotResult r)
        {
            var links = Links.Find(Query.Between("_id", DocumentMapper.CompositeId(itemId, 1), DocumentMapper.CompositeId(itemId, int.MaxValue)));
            foreach (var link in links)
            {
                var effect = Effects.FindById(link["effect_id"]);
                if (effect == null) throw new InvalidOperationException($"EffectDefinition({link["effect_id"]}) 없음");
                r.Items.Add(effect["_id"].AsInt32); r.Items.Add(effect["effect_type"].AsInt32); r.Items.Add(effect["value"].AsInt32);
            }
        }

        protected void RunTransaction(Func<bool> body, HotResult r)
        {
            if (!Db.BeginTrans()) throw new InvalidOperationException("LiteDB 트랜잭션 시작 실패");
            bool committed = false;
            try
            {
                if (body())
                {
                    if (!Db.Commit()) throw new InvalidOperationException("LiteDB 커밋 실패");
                    committed = true;
                }
            }
            finally
            {
                if (!committed) Db.Rollback();
            }
            if (!committed) { r.Clear(); r.Status = HotCode.RolledBack; }
        }

        /// <summary>측정 밖: 체크포인트 후 메모리 바이트를 임시 파일로 쓰고, 세션 전용 인덱스를 지운 뒤 기존 Builder.Read로 복원한다.</summary>
        public override CanonicalDataSet ExportState(string scratchDirectory)
        {
            Directory.CreateDirectory(scratchDirectory);
            string path = Path.Combine(scratchDirectory, $"export-{Guid.NewGuid():N}.db");
            string logPath = Path.Combine(scratchDirectory, Path.GetFileNameWithoutExtension(path) + "-log.db");
            try
            {
                Db.Checkpoint();
                File.WriteAllBytes(path, data.ToArray());
                using (var copy = new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct }))
                {
                    if (!copy.GetCollection(IndexedCollection).DropIndex(ZoneIndexName)) throw new InvalidOperationException($"{ZoneIndexName} 제거 실패");
                    copy.Checkpoint();
                }
                return builder.Read(path).Data;
            }
            finally
            {
                foreach (var f in new[] { path, logPath })
                    if (File.Exists(f)) File.Delete(f);
            }
        }

        public override void Dispose()
        {
            Db.Dispose();
            data.Dispose();
            log.Dispose();
        }
    }

    /// <summary>LiteDB Relational·Sparse: 모델별 평면 컬렉션 (Sparse Entity 문서의 attributes는 문서 전체 갱신으로 보존된다).</summary>
    public sealed partial class LiteDbFlatSession : LiteDbSessionBase
    {
        readonly ILiteCollection<BsonDocument> entities, transforms, inventory, equipment, statuses, skills;

        public LiteDbFlatSession(string dbPath, DataShape shape) : base(dbPath, shape, "v2_transform_state", "$.zone_id")
        {
            if (shape == DataShape.Document) throw new ArgumentException("Document는 LiteDbDocumentSession을 사용", nameof(shape));
            entities = Db.GetCollection("v2_entity_state");
            transforms = Db.GetCollection("v2_transform_state");
            inventory = Db.GetCollection("v2_inventory_entry");
            equipment = Db.GetCollection("v2_equipment_state");
            statuses = Db.GetCollection("v2_status_instance");
            skills = Db.GetCollection("v2_skill_state");
        }

        protected override void GetHp(int entityId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            r.Status = HotCode.Ok; r.V0 = e["current_hp"].AsInt32;
        }

        bool DamageEntity(int entityId, int amount, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return false;
            Damage(e, "current_hp", "is_alive", amount, r);
            if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
            return true;
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            if (DamageEntity(entityId, amount, r)) r.Status = HotCode.Ok;
        }

        bool Move(int entityId, float x, float y)
        {
            var t = transforms.FindById(entityId);
            if (t == null) return false;
            t["pos_x"] = (double)x; t["pos_y"] = (double)y;
            if (!transforms.Update(t)) throw new InvalidOperationException($"Transform {entityId} 갱신 실패");
            return true;
        }

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (Move(entityId, x, y)) r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            r.Status = HotCode.Ok;
            r.V0 = e["level"].AsInt32; r.V1 = e["current_hp"].AsInt32; r.V2 = e["max_hp"].AsInt32; r.V3 = e["current_mp"].AsInt32;
            r.V4 = e["max_mp"].AsInt32; r.V5 = e["attack"].AsInt32; r.V6 = e["defense"].AsInt32; r.V7 = e["is_alive"].AsBoolean ? 1 : 0;
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            var eq = equipment.FindById(DocumentMapper.CompositeId(entityId, (int)SlotType.MainHand));
            var inv = eq == null ? null : inventory.FindById(eq["instance_id"]);
            if (inv == null || inv["owner_id"].AsInt32 != entityId)
            {
                if (entities.FindById(entityId) != null) r.Status = HotCode.NotEquipped;
                return;
            }
            int itemId = inv["item_id"].AsInt32;
            if (Items.FindById(itemId) == null) throw new InvalidOperationException($"ItemDefinition({itemId}) 없음");
            r.Status = HotCode.Ok; r.V0 = inv["_id"].AsInt32; r.V1 = itemId; r.V2 = inv["durability"].AsInt32;
            AppendEffects(itemId, r);
        }

        void Tick(int entityId, int instanceId, HotResult r)
        {
            var s = statuses.FindById(instanceId);
            if (s == null || s["entity_id"].AsInt32 != entityId) return;
            int remaining = s["remaining_ticks"].AsInt32;
            if (remaining > 1)
            {
                s["remaining_ticks"] = remaining - 1;
                if (!statuses.Update(s)) throw new InvalidOperationException($"Status {instanceId} 갱신 실패");
                r.Status = HotCode.Ok; r.V0 = remaining - 1;
            }
            else
            {
                if (!statuses.Delete(instanceId)) throw new InvalidOperationException($"Status {instanceId} 삭제 실패");
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r) => Tick(entityId, statusInstanceId, r);

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            var k = skills.FindById(DocumentMapper.CompositeId(entityId, skillId));
            if (k == null) return;
            int cd = k["remaining_cooldown"].AsInt32;
            if (cd > 0)
            {
                k["remaining_cooldown"] = --cd;
                if (!skills.Update(k)) throw new InvalidOperationException($"Skill ({entityId}, {skillId}) 갱신 실패");
            }
            r.Status = HotCode.Ok; r.V0 = cd;
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            RunTransaction(() =>
            {
                for (int i = start; i < start + count; i++)
                    if (!Move(ids[i], xs[i], ys[i])) return false;
                return true;
            }, r);
            if (r.Status != HotCode.RolledBack) { r.Status = HotCode.Ok; r.V0 = count; }
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            var where = Query.And(Query.EQ("zone_id", zoneId), Query.Between("pos_x", (double)minX, (double)maxX), Query.Between("pos_y", (double)minY, (double)maxY));
            foreach (var t in transforms.Query().Where(where).OrderBy("_id").ToEnumerable()) r.Items.Add(t["_id"].AsInt32);
            r.Status = HotCode.Ok; r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            int hp = 0, alive = 0;
            RunTransaction(() =>
            {
                if (!DamageEntity(entityId, amount, r)) return false;
                hp = r.V0; alive = r.V1;
                r.Status = HotCode.NotFound;
                Tick(entityId, statusInstanceId, r);
                return r.Status != HotCode.NotFound;
            }, r);
            if (r.Status == HotCode.RolledBack) return;
            r.V3 = r.Status; r.V2 = r.V0;
            r.Status = HotCode.Ok; r.V0 = hp; r.V1 = alive;
        }

        public override bool PeekPosition(int entityId, out float x, out float y)
        {
            x = y = 0;
            var t = transforms.FindById(entityId);
            if (t == null) return false;
            x = (float)t["pos_x"].AsDouble; y = (float)t["pos_y"].AsDouble;
            return true;
        }

        public override bool PeekStatus(int entityId, int statusInstanceId, out int remaining)
        {
            remaining = 0;
            var s = statuses.FindById(statusInstanceId);
            if (s == null || s["entity_id"].AsInt32 != entityId) return false;
            remaining = s["remaining_ticks"].AsInt32;
            return true;
        }
    }

    /// <summary>LiteDB Document: Entity 루트 문서의 중첩 stats·transform·배열을 직접 갱신한다.</summary>
    public sealed partial class LiteDbDocumentSession : LiteDbSessionBase
    {
        readonly ILiteCollection<BsonDocument> entities;

        public LiteDbDocumentSession(string dbPath) : base(dbPath, DataShape.Document, DocumentMapper.EntitiesCollection, "$.transform.zone_id")
        {
            entities = Db.GetCollection(DocumentMapper.EntitiesCollection);
        }

        static int IndexOf(BsonArray array, string field, int value)
        {
            for (int i = 0; i < array.Count; i++)
                if (array[i][field].AsInt32 == value) return i;
            return -1;
        }

        protected override void GetHp(int entityId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            r.Status = HotCode.Ok; r.V0 = e["stats"]["current_hp"].AsInt32;
        }

        protected override void ApplyDamage(int entityId, int amount, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            Damage(e["stats"].AsDocument, "current_hp", "is_alive", amount, r);
            if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
            r.Status = HotCode.Ok;
        }

        bool Move(int entityId, float x, float y)
        {
            var e = entities.FindById(entityId);
            if (e == null || !e["transform"].IsDocument) return false;
            var t = e["transform"].AsDocument;
            t["pos_x"] = (double)x; t["pos_y"] = (double)y;
            if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
            return true;
        }

        protected override void SetPosition(int entityId, float x, float y, HotResult r)
        {
            if (Move(entityId, x, y)) r.Status = HotCode.Ok;
        }

        protected override void GetCombatStats(int entityId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            var s = e["stats"].AsDocument;
            r.Status = HotCode.Ok;
            r.V0 = e["level"].AsInt32; r.V1 = s["current_hp"].AsInt32; r.V2 = s["max_hp"].AsInt32; r.V3 = s["current_mp"].AsInt32;
            r.V4 = s["max_mp"].AsInt32; r.V5 = s["attack"].AsInt32; r.V6 = s["defense"].AsInt32; r.V7 = s["is_alive"].AsBoolean ? 1 : 0;
        }

        protected override void GetMainHand(int entityId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            var equipment = e["equipment"].AsArray;
            int slot = IndexOf(equipment, "slot_type", (int)SlotType.MainHand);
            var inventory = e["inventory"].AsArray;
            int inv = slot < 0 ? -1 : IndexOf(inventory, "instance_id", equipment[slot]["instance_id"].AsInt32);
            if (inv < 0) { r.Status = HotCode.NotEquipped; return; }
            var entry = inventory[inv];
            int itemId = entry["item_id"].AsInt32;
            if (Items.FindById(itemId) == null) throw new InvalidOperationException($"ItemDefinition({itemId}) 없음");
            r.Status = HotCode.Ok; r.V0 = entry["instance_id"].AsInt32; r.V1 = itemId; r.V2 = entry["durability"].AsInt32;
            AppendEffects(itemId, r);
        }

        /// <summary>문서를 읽어 상태 배열을 갱신한다. 저장은 호출자가 한다.</summary>
        static void Tick(BsonDocument e, int instanceId, HotResult r)
        {
            var statuses = e["statuses"].AsArray;
            int i = IndexOf(statuses, "instance_id", instanceId);
            if (i < 0) return;
            int remaining = statuses[i]["remaining_ticks"].AsInt32;
            if (remaining > 1)
            {
                statuses[i]["remaining_ticks"] = remaining - 1;
                r.Status = HotCode.Ok; r.V0 = remaining - 1;
            }
            else
            {
                statuses.RemoveAt(i);
                r.Status = HotCode.Expired; r.V0 = 0;
            }
        }

        protected override void TickStatus(int entityId, int statusInstanceId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            Tick(e, statusInstanceId, r);
            if (r.Status != HotCode.NotFound && !entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
        }

        protected override void TickCooldown(int entityId, int skillId, HotResult r)
        {
            var e = entities.FindById(entityId);
            if (e == null) return;
            var skills = e["skills"].AsArray;
            int i = IndexOf(skills, "skill_id", skillId);
            if (i < 0) return;
            int cd = skills[i]["remaining_cooldown"].AsInt32;
            if (cd > 0)
            {
                skills[i]["remaining_cooldown"] = --cd;
                if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
            }
            r.Status = HotCode.Ok; r.V0 = cd;
        }

        protected override void MoveBatch(int[] ids, float[] xs, float[] ys, int start, int count, HotResult r)
        {
            RunTransaction(() =>
            {
                for (int i = start; i < start + count; i++)
                    if (!Move(ids[i], xs[i], ys[i])) return false;
                return true;
            }, r);
            if (r.Status != HotCode.RolledBack) { r.Status = HotCode.Ok; r.V0 = count; }
        }

        protected override void QueryRange(int zoneId, float minX, float minY, float maxX, float maxY, HotResult r)
        {
            var where = Query.And(Query.EQ("$.transform.zone_id", zoneId), Query.Between("$.transform.pos_x", (double)minX, (double)maxX), Query.Between("$.transform.pos_y", (double)minY, (double)maxY));
            foreach (var e in entities.Query().Where(where).OrderBy("_id").ToEnumerable()) r.Items.Add(e["_id"].AsInt32);
            r.Status = HotCode.Ok; r.V0 = r.Items.Count;
        }

        protected override void DamageWithStatus(int entityId, int amount, int statusInstanceId, HotResult r)
        {
            int hp = 0, alive = 0;
            RunTransaction(() =>
            {
                // 첫 갱신(HP)을 실제로 저장한 뒤 상태 키를 확인한다. 없으면 트랜잭션 롤백이 HP를 되돌린다.
                var e = entities.FindById(entityId);
                if (e == null) return false;
                Damage(e["stats"].AsDocument, "current_hp", "is_alive", amount, r);
                if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
                hp = r.V0; alive = r.V1;
                r.Status = HotCode.NotFound;
                Tick(e, statusInstanceId, r);
                if (r.Status == HotCode.NotFound) return false;
                if (!entities.Update(e)) throw new InvalidOperationException($"Entity {entityId} 갱신 실패");
                return true;
            }, r);
            if (r.Status == HotCode.RolledBack) return;
            r.V3 = r.Status; r.V2 = r.V0;
            r.Status = HotCode.Ok; r.V0 = hp; r.V1 = alive;
        }

        public override bool PeekPosition(int entityId, out float x, out float y)
        {
            x = y = 0;
            var e = entities.FindById(entityId);
            if (e == null || !e["transform"].IsDocument) return false;
            x = (float)e["transform"]["pos_x"].AsDouble; y = (float)e["transform"]["pos_y"].AsDouble;
            return true;
        }

        public override bool PeekStatus(int entityId, int statusInstanceId, out int remaining)
        {
            remaining = 0;
            var e = entities.FindById(entityId);
            if (e == null) return false;
            var statuses = e["statuses"].AsArray;
            int i = IndexOf(statuses, "instance_id", statusInstanceId);
            if (i < 0) return false;
            remaining = statuses[i]["remaining_ticks"].AsInt32;
            return true;
        }
    }
}
