using System;
using System.Collections.Generic;
using System.Linq;
using LiteDB;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchC
{
    /// <summary>Captures only actual BSON documents related to a command's target and WorldState.
    /// A turn retains changed document images keyed by collection and actual _id.</summary>
    public sealed class LiteDbHistoryStrategy : HistoryStrategy
    {
        LiteDbSessionBase Db => (LiteDbSessionBase)Session;
        Dictionary<(string Collection, BsonValue Id), Change<byte[]>> delta;
        Dictionary<(string Collection, BsonValue Id), byte[]> before;
        int entity;
        bool cascade;

        public override string Name => "LiteDbHistory";
        public override bool Supports(HotPathSession s) => s is LiteDbSessionBase;
        public override object Baseline(out long bytes) { bytes = 0; return null; }
        public override void BeginTurn() { delta = new Dictionary<(string, BsonValue), Change<byte[]>>(); }
        public override void AbortTurn() { delta = null; before = null; }
        static bool Equal(byte[] a, byte[] b) => a == null ? b == null : b != null && a.SequenceEqual(b);

        public override void BeforeCommand(in TraceCommand command)
        {
            entity = HistoryTargets.Entity(Session, command);
            cascade = HistoryTargets.Cascade(command);
            before = entity == 0 ? null : Db.CaptureHistoryDocuments(entity, cascade);
        }

        public override void AfterCommand(in TraceCommand command, HotResult result)
        {
            if (before == null) return;
            var after = Db.CaptureHistoryDocuments(entity, cascade);
            // A document containing an incoming relation is no longer selected after the
            // relation is removed. Re-read its actual key to capture its remaining fields.
            foreach (var key in before.Keys)
                if (!after.ContainsKey(key))
                {
                    var current = Db.HistoryDocument(key.Collection, key.Id);
                    if (current != null) after.Add(key, current);
                }
            HistoryChanges.Merge(delta, HistoryChanges.Diff(before, after, Equal), Equal);
            before = null;
        }

        public override void BeforeCommit() { before = Db.CaptureHistoryDocuments(0, false); }
        public override object EndTurn(out long bytes)
        {
            HistoryChanges.Merge(delta, HistoryChanges.Diff(before, Db.CaptureHistoryDocuments(0, false), Equal), Equal);
            bytes = delta.Sum(x => (long)(x.Value.Before?.Length ?? 0) + (x.Value.After?.Length ?? 0));
            var result = delta; AbortTurn(); return result;
        }

        public override void Move(IReadOnlyList<Checkpoint> cps, int from, int to)
        {
            Db.BeginUnit();
            try
            {
                if (to < from)
                    for (int i = from; i > to; i--) Apply(cps[i], true);
                else
                    for (int i = from + 1; i <= to; i++) Apply(cps[i], false);
                Db.CommitUnit();
            }
            catch { Db.RollbackUnit(); throw; }
        }

        void Apply(Checkpoint cp, bool undo)
        {
            var changes = (Dictionary<(string Collection, BsonValue Id), Change<byte[]>>)cp.Payload;
            foreach (var kv in changes)
            {
                var expected = undo ? kv.Value.After : kv.Value.Before;
                var desired = undo ? kv.Value.Before : kv.Value.After;
                if (!Equal(Db.HistoryDocument(kv.Key.Collection, kv.Key.Id), expected))
                    throw new InvalidOperationException($"LiteDB 이력 현재 값 불일치: {kv.Key}");
                Db.ApplyHistoryDocument(kv.Key.Collection, kv.Key.Id, desired);
            }
        }
    }
}

namespace SQLiteMemoryEngine.ResearchB
{
    public abstract partial class LiteDbSessionBase
    {
        internal byte[] HistoryDocument(string collection, BsonValue id)
        {
            var doc = Col(collection).FindById(id);
            return doc == null ? null : BsonSerializer.Serialize(doc);
        }

        internal void ApplyHistoryDocument(string collection, BsonValue id, byte[] image)
        {
            var c = Col(collection);
            if (image == null)
            {
                if (!c.Delete(id)) throw new InvalidOperationException("이력 삭제 대상 없음");
                return;
            }
            var doc = BsonSerializer.Deserialize(image);
            if (!doc["_id"].Equals(id)) throw new InvalidOperationException("이력 BSON 키 불일치");
            c.Upsert(doc);
        }

        internal Dictionary<(string Collection, BsonValue Id), byte[]> CaptureHistoryDocuments(int entityId, bool cascade)
        {
            var result = new Dictionary<(string, BsonValue), byte[]>();
            var names = new HashSet<string>(Db.GetCollectionNames());
            void Add(string name, BsonDocument doc)
            {
                if (doc != null) result[(name, doc["_id"])] = BsonSerializer.Serialize(doc);
            }
            void Find(string name, string field)
            {
                if (!names.Contains(name)) return;
                foreach (var doc in Col(name).Find(Query.EQ(field, entityId))) Add(name, doc);
            }
            Add(DocumentMapper.WorldCollection, WorldDoc());
            if (entityId <= 0) return result;
            if (Shape == "Document")
            {
                string name = DocumentMapper.EntitiesCollection;
                Add(name, Col(name).FindById(entityId));
                if (cascade)
                    foreach (var doc in Col(name).FindAll())
                        if (doc["relations"].AsArray.Any(r => r.AsDocument["target_id"].AsInt32 == entityId))
                            Add(name, doc);
                return result;
            }
            Add("v2_entity_state", Col("v2_entity_state").FindById(entityId));
            Add("v2_transform_state", Col("v2_transform_state").FindById(entityId));
            Find("v2_inventory_entry", "owner_id");
            foreach (string name in new[] { "v2_equipment_state", "v2_status_instance", "v2_skill_state", "v2_quest_state",
                "v2_party_member", "v2_entity_attribute" }) Find(name, "entity_id");
            Find("v2_entity_relation", "source_id");
            Find("v2_entity_relation", "target_id");
            return result;
        }
    }
}
