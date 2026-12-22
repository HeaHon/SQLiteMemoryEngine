using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchC
{
    // A command can modify only its target, the related records removed with that target,
    // and WorldState. A newly spawned entity uses the current NextEntityId.
    internal static class HistoryTargets
    {
        internal static int Entity(HotPathSession session, in TraceCommand command)
        {
            if (!command.IsCold)
                return command.Hot.Op == HotOp.H02 || command.Hot.Op == HotOp.H03 ||
                    command.Hot.Op == HotOp.H06 || command.Hot.Op == HotOp.H07 ? command.Hot.EntityId : 0;
            var c = command.Cold;
            switch (c.Op)
            {
                case ColdOp.C03: case ColdOp.C04: case ColdOp.C05: case ColdOp.C06: case ColdOp.C08: case ColdOp.M01:
                    return c.EntityId;
                case ColdOp.C09:
                    return c.Mode == 1 ? c.EntityId : WorldTurn.Read(session).NextEntity;
                default: return 0;
            }
        }

        internal static bool Cascade(in TraceCommand command) =>
            command.IsCold && command.Cold.Op == ColdOp.C09 && command.Cold.Mode == 1;
    }

    internal sealed class Change<T> where T : class
    {
        public T Before, After;
        public Change(T before, T after) { Before = before; After = after; }
    }

    internal static class HistoryChanges
    {
        internal static Dictionary<TKey, Change<T>> Diff<TKey, T>(Dictionary<TKey, T> before,
            Dictionary<TKey, T> after, Func<T, T, bool> equal) where T : class
        {
            var changes = new Dictionary<TKey, Change<T>>();
            foreach (var key in before.Keys.Concat(after.Keys).Distinct())
            {
                before.TryGetValue(key, out var a);
                after.TryGetValue(key, out var b);
                if (!equal(a, b)) changes.Add(key, new Change<T>(a, b));
            }
            return changes;
        }

        internal static void Merge<TKey, T>(Dictionary<TKey, Change<T>> target,
            Dictionary<TKey, Change<T>> step, Func<T, T, bool> equal) where T : class
        {
            foreach (var kv in step)
            {
                if (target.TryGetValue(kv.Key, out var previous))
                    target[kv.Key] = new Change<T>(previous.Before, kv.Value.After);
                else target.Add(kv.Key, kv.Value);
                if (equal(target[kv.Key].Before, target[kv.Key].After)) target.Remove(kv.Key);
            }
        }
    }

    internal interface ICollectionHistorySource
    {
        RuntimeData CaptureHistoryRows(int entityId);
    }

    // Typed row data uses the same lossless codec as portable saves. Only actual changed
    // rows are retained; a full state is read once when reconstructing a collection.
    internal static class CollectionHistoryRows
    {
        internal static readonly string[] Models = { "Entities", "Transforms", "Inventory", "Equipment", "Statuses", "Skills", "Quests", "Relations", "PartyMembers", "Attributes" };
        static readonly string[][] Keys =
        {
            new[] { "entityId" }, new[] { "entityId" }, new[] { "instanceId" }, new[] { "entityId", "slotType" },
            new[] { "instanceId" }, new[] { "entityId", "skillId" }, new[] { "entityId", "questId" },
            new[] { "sourceId", "targetId", "relationType" }, new[] { "partyId", "entityId" }, new[] { "entityId", "attributeId" }
        };
        internal static Dictionary<(string Model, string Key), JObject> Encode(RuntimeData data)
        {
            var json = PortableState.Encode(data);
            var output = new Dictionary<(string, string), JObject> { [("World", "")] = (JObject)json["World"] };
            for (int i = 0; i < Models.Length; i++)
                foreach (JObject row in (JArray)json[Models[i]])
                    output.Add((Models[i], string.Join("/", Keys[i].Select(k => ((long)row[k]).ToString("D10")))), row);
            return output;
        }

        internal static RuntimeData Decode(Dictionary<(string Model, string Key), JObject> rows)
        {
            var json = new JObject { ["World"] = rows[("World", "")].DeepClone() };
            foreach (string model in Models)
                json[model] = new JArray(rows.Where(x => x.Key.Model == model).OrderBy(x => x.Key.Key, StringComparer.Ordinal).Select(x => x.Value.DeepClone()));
            return PortableState.Decode(json);
        }

        internal static long Size(Dictionary<(string Model, string Key), Change<JObject>> changes) =>
            changes.Sum(x => (long)Encoding.UTF8.GetByteCount(x.Key.Model + x.Key.Key) +
                Size(x.Value.Before) + Size(x.Value.After));
        static long Size(JObject value) => value == null ? 0 : Encoding.UTF8.GetByteCount(value.ToString(Formatting.None));
    }

    /// <summary>Command Pattern retains inverse mementos per command and re-executes commands on Redo.
    /// Delta Snapshot aggregates before/after images by changed row key for the entire turn.</summary>
    public sealed class CollectionHistoryStrategy : HistoryStrategy
    {
        sealed class CommandEntry
        {
            public TraceCommand Command;
            public int[] Result;
            public Dictionary<(string Model, string Key), Change<JObject>> Changes;
        }

        sealed class Turn
        {
            public List<CommandEntry> Commands = new List<CommandEntry>();
            public Dictionary<(string Model, string Key), Change<JObject>> Delta = new Dictionary<(string, string), Change<JObject>>();
            public Dictionary<(string Model, string Key), Change<JObject>> World;
        }

        readonly string scratch;
        readonly bool commandPattern;
        Turn turn;
        int target;
        Dictionary<(string Model, string Key), JObject> before;

        public CollectionHistoryStrategy(string scratchDirectory, bool commandPattern)
        { scratch = scratchDirectory; this.commandPattern = commandPattern; }
        public override string Name => commandPattern ? "CSharpCommand" : "CSharpDelta";
        public override bool Supports(HotPathSession s) => s is ICollectionHistorySource;
        public override object Baseline(out long bytes) { bytes = 0; return null; }
        public override void BeginTurn() { turn = new Turn(); }
        public override void AbortTurn() { turn = null; before = null; }

        Dictionary<(string Model, string Key), JObject> Capture(int id) =>
            CollectionHistoryRows.Encode(((ICollectionHistorySource)Session).CaptureHistoryRows(id));

        public override void BeforeCommand(in TraceCommand command)
        {
            target = HistoryTargets.Entity(Session, command);
            before = target == 0 ? null : Capture(target);
        }

        public override void AfterCommand(in TraceCommand command, HotResult result)
        {
            var changes = before == null ? new Dictionary<(string, string), Change<JObject>>() :
                HistoryChanges.Diff(before, Capture(target), JToken.DeepEquals);
            if (commandPattern)
            {
                var values = new List<int>(); result.AppendTo(values);
                turn.Commands.Add(new CommandEntry { Command = command, Result = values.ToArray(), Changes = changes });
            }
            else HistoryChanges.Merge(turn.Delta, changes, JToken.DeepEquals);
            before = null;
        }

        public override void BeforeCommit() { before = Capture(0); }

        public override object EndTurn(out long bytes)
        {
            turn.World = HistoryChanges.Diff(before, Capture(0), JToken.DeepEquals);
            if (commandPattern)
                bytes = CollectionHistoryRows.Size(turn.World) + turn.Commands.Sum(c =>
                    CollectionHistoryRows.Size(c.Changes) + (long)c.Result.Length * sizeof(int));
            else
            {
                HistoryChanges.Merge(turn.Delta, turn.World, JToken.DeepEquals);
                turn.World = null;
                bytes = CollectionHistoryRows.Size(turn.Delta);
            }
            var completed = turn;
            AbortTurn();
            return completed;
        }

        static void Apply(Dictionary<(string Model, string Key), JObject> state,
            Dictionary<(string Model, string Key), Change<JObject>> changes, bool undo)
        {
            foreach (var item in changes)
            {
                var expected = undo ? item.Value.After : item.Value.Before;
                state.TryGetValue(item.Key, out var current);
                if (!JToken.DeepEquals(current, expected)) throw new InvalidOperationException("이력 적용 이전 값 불일치: " + item.Key);
                var desired = undo ? item.Value.Before : item.Value.After;
                if (desired == null) state.Remove(item.Key); else state[item.Key] = desired;
            }
        }

        HotPathSession Rebuild(CanonicalDataSet current, RuntimeData runtime)
        {
            var data = new CanonicalDataSet(current.Complexity, current.Master, runtime);
            if (CanonicalStateValidator.Validate(data).Count != 0) throw new InvalidOperationException("복구된 컬렉션 상태 불변 조건 위반");
            return Session is OptimizedCollectionSession ? (HotPathSession)new OptimizedCollectionSession(data) : new CollectionSession(data);
        }

        public override void Move(IReadOnlyList<Checkpoint> cps, int from, int to)
        {
            var current = Session.ExportState(scratch);
            HotPathSession candidate = null;
            try
            {
                if (commandPattern && to > from)
                {
                    candidate = Rebuild(current, current.Runtime);
                    var result = new HotResult();
                    for (int i = from + 1; i <= to; i++)
                    {
                        var payload = (Turn)cps[i].Payload;
                        candidate.BeginTick();
                        try
                        {
                            foreach (var entry in payload.Commands)
                            {
                                TraceRunner.Run(candidate, entry.Command, result);
                                var values = new List<int>(); result.AppendTo(values);
                                if (!values.SequenceEqual(entry.Result)) throw new InvalidOperationException("Redo 명령 결과 불일치");
                            }
                            WorldTurn.Advance(candidate);
                            candidate.CommitTick();
                        }
                        catch { candidate.RollbackTick(); throw; }
                        var world = WorldTurn.Read(candidate);
                        if (world.Tick != cps[i].Tick || world.Turn != cps[i].Turn || world.Random != cps[i].Random)
                            throw new InvalidOperationException("Redo World 일치 실패");
                    }
                }
                else
                {
                    var rows = CollectionHistoryRows.Encode(current.Runtime);
                    if (to < from)
                        for (int i = from; i > to; i--)
                        {
                            var payload = (Turn)cps[i].Payload;
                            if (commandPattern)
                            {
                                Apply(rows, payload.World, true);
                                for (int c = payload.Commands.Count - 1; c >= 0; c--) Apply(rows, payload.Commands[c].Changes, true);
                            }
                            else Apply(rows, payload.Delta, true);
                        }
                    else
                        for (int i = from + 1; i <= to; i++) Apply(rows, ((Turn)cps[i].Payload).Delta, false);
                    candidate = Rebuild(current, CollectionHistoryRows.Decode(rows));
                }
                if (cps[to].StateHash != null && CanonicalStateHash.Compute(candidate.ExportState(scratch)) != cps[to].StateHash)
                    throw new InvalidOperationException("복구 대상 체크포인트 해시 불일치");
                var old = Session; Session = candidate; candidate = null; old.Dispose();
            }
            finally { candidate?.Dispose(); }
        }
    }
}

namespace SQLiteMemoryEngine.ResearchB
{
    using SQLiteMemoryEngine.ResearchC;

    public sealed partial class CollectionSession : ICollectionHistorySource
    {
        RuntimeData ICollectionHistorySource.CaptureHistoryRows(int id)
        {
            var state = new RuntimeData(world);
            if (id <= 0) return state;
            if (entities.TryGetValue(id, out var e)) state.Entities.Add(e);
            if (transforms.TryGetValue(id, out var t)) state.Transforms.Add(t);
            state.Inventory.AddRange(inventory.Values.Where(x => x.OwnerId == id));
            state.Equipment.AddRange(equipment.Values.Where(x => x.EntityId == id));
            state.Statuses.AddRange(statuses.Values.Where(x => x.EntityId == id));
            state.Skills.AddRange(skills.Values.Where(x => x.EntityId == id));
            state.Quests.AddRange(quests.Values.Where(x => x.EntityId == id));
            state.Relations.AddRange(relations.Where(x => x.SourceId == id || x.TargetId == id));
            state.PartyMembers.AddRange(party.Where(x => x.EntityId == id));
            state.Attributes.AddRange(attributes.Values.Where(x => x.EntityId == id));
            return state;
        }
    }

    public sealed partial class OptimizedCollectionSession : ICollectionHistorySource
    {
        RuntimeData ICollectionHistorySource.CaptureHistoryRows(int id)
        {
            var state = new RuntimeData(world);
            if (id <= 0) return state;
            if (entitySlot.TryGetValue(id, out int e))
            {
                state.Entities.Add(new EntityState(id, eDefinition[e], (EntityType)eType[e], eLevel[e], eHp[e], eMaxHp[e], eMp[e], eMaxMp[e], eAtk[e], eDef[e], eAlive[e]));
                if (tHas[e]) state.Transforms.Add(new TransformState(id, tZone[e], tX[e], tY[e], tZ[e]));
                if (eMainHand[e] != 0) state.Equipment.Add(new EquipmentState(id, SlotType.MainHand, eMainHand[e]));
                if (eBody[e] != 0) state.Equipment.Add(new EquipmentState(id, SlotType.Body, eBody[e]));
            }
            if (ownerInv.TryGetValue(id, out var slots))
                foreach (int i in slots)
                    if (invLive[i]) state.Inventory.Add(new InventoryEntry(invId[i], id, invItem[i], invQty[i], invDur[i]));
            foreach (var kv in statusSlot)
                if (sEntity[kv.Value] == id)
                    state.Statuses.Add(new StatusInstance(kv.Key, id, sStatus[kv.Value], sStacks[kv.Value], sRemain[kv.Value]));
            foreach (int s in skillSlot.Values)
                if (kEntity[s] == id) state.Skills.Add(new SkillState(id, kSkill[s], kCd[s]));
            state.Quests.AddRange(quests.Values.Where(x => x.EntityId == id));
            state.Relations.AddRange(relations.Where(x => x.SourceId == id || x.TargetId == id));
            state.PartyMembers.AddRange(party.Where(x => x.EntityId == id));
            state.Attributes.AddRange(attributes.Values.Where(x => x.EntityId == id));
            return state;
        }
    }
}
