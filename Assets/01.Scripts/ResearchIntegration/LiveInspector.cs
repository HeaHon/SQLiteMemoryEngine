using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    public interface ILiveInspector
    {
        string[] Models();
        string Page(string model, int offset, int limit);
    }
    public static class LiveRows
    {
        public static string Show<T>(IEnumerable<T> rows, int count, int offset, int limit) => $"Rows {count} | offset {offset}\n" + string.Join("\n", rows.Skip(offset).Take(limit).Select(r => JsonConvert.SerializeObject(r)));
    }
}
namespace SQLiteMemoryEngine.ResearchB
{
    using SQLiteMemoryEngine.ResearchIntegration;
    public abstract partial class SqliteSessionBase : ILiveInspector
    {
        public string[] Models() => SqliteV2FormatBuilder.Query(Db, "SELECT name FROM sqlite_schema WHERE type='table' ORDER BY name").Select(r => (string)r[0]).ToArray();
        public string Page(string model, int offset, int limit)
        {
            if (!Models().Contains(model)) throw new ArgumentException(model);
            string table = "\"" + model.Replace("\"", "\"\"") + "\"";
            var cols = SqliteV2FormatBuilder.Query(Db, "PRAGMA table_info(" + table + ")");
            var keys = cols.Where(c => Convert.ToInt32(c[5]) > 0).OrderBy(c => Convert.ToInt32(c[5])).Select(c => "\"" + ((string)c[1]).Replace("\"", "\"\"") + "\"");
            var order = string.Join(",", keys);
            var rows = SqliteV2FormatBuilder.Query(Db, $"SELECT * FROM {table} ORDER BY {(order.Length == 0 ? "rowid" : order)} LIMIT {limit} OFFSET {offset}");
            return $"Rows {SqliteV2FormatBuilder.Query(Db, "SELECT COUNT(*) FROM " + table)[0][0]} | offset {offset}\n" + string.Join(" | ", cols.Select(c => c[1] + ":" + c[2])) + "\n" + string.Join("\n", rows.Select(r => JsonConvert.SerializeObject(r)));
        }
    }
    public abstract partial class LiteDbSessionBase : ILiveInspector
    {
        public string[] Models() => Db.GetCollectionNames().OrderBy(n => n).ToArray();
        public string Page(string model, int offset, int limit)
        {
            if (!Models().Contains(model)) throw new ArgumentException(model);
            var col = Db.GetCollection<LiteDB.BsonDocument>(model);
            return $"Rows {col.Count()} | offset {offset}\n" + string.Join("\n", col.Find(LiteDB.Query.All("_id", 1), offset, limit).Select(d => d.ToString()));
        }
    }
    public sealed partial class CollectionSession : ILiveInspector
    {
        public string[] Models() => new[] { "Entity", "Transform", "Inventory", "Equipment", "Status", "Skill" };
        public string Page(string model, int offset, int limit)
        {
            switch (model)
            {
                case "Entity": return LiveRows.Show(entities.OrderBy(p => p.Key).Select(p => p.Value), entities.Count, offset, limit);
                case "Transform": return LiveRows.Show(transforms.OrderBy(p => p.Key).Select(p => p.Value), transforms.Count, offset, limit);
                case "Inventory": return LiveRows.Show(inventory.OrderBy(p => p.Key).Select(p => p.Value), inventory.Count, offset, limit);
                case "Equipment": return LiveRows.Show(equipment.OrderBy(p => p.Key).Select(p => p.Value), equipment.Count, offset, limit);
                case "Status": return LiveRows.Show(statuses.OrderBy(p => p.Key).Select(p => p.Value), statuses.Count, offset, limit);
                case "Skill": return LiveRows.Show(skills.OrderBy(p => p.Key).Select(p => p.Value), skills.Count, offset, limit);
                default: throw new ArgumentException(model);
            }
        }
    }
    public sealed partial class OptimizedCollectionSession : ILiveInspector
    {
        public string[] Models() => new[] { "Entity", "Transform", "Inventory", "Status", "Skill" };
        public string Page(string model, int offset, int limit)
        {
            switch (model)
            {
                case "Entity": return LiveRows.Show(entitySlot.OrderBy(p => p.Key).Select(p => new { Id=p.Key, Hp=eHp[p.Value], Mp=eMp[p.Value], Level=eLevel[p.Value], Alive=eAlive[p.Value] }), entitySlot.Count, offset, limit);
                case "Transform": return LiveRows.Show(entitySlot.Where(p => tHas[p.Value]).OrderBy(p => p.Key).Select(p => new { Id=p.Key, X=tX[p.Value], Y=tY[p.Value], Z=tZ[p.Value], Zone=tZone[p.Value] }), entitySlot.Count(p => tHas[p.Value]), offset, limit);
                case "Inventory": return LiveRows.Show(invSlot.OrderBy(p => p.Key).Select(p => new { Id=p.Key, Owner=invOwner[p.Value], Item=invItem[p.Value], Quantity=invQty[p.Value] }), invSlot.Count, offset, limit);
                case "Status": return LiveRows.Show(statusSlot.OrderBy(p => p.Key).Select(p => new { Id=p.Key, Owner=sEntity[p.Value], Status=sStatus[p.Value], Remaining=sRemain[p.Value] }), statusSlot.Count, offset, limit);
                case "Skill": return LiveRows.Show(skillSlot.OrderBy(p => p.Key).Select(p => new { Entity=kEntity[p.Value], Skill=kSkill[p.Value], Cooldown=kCd[p.Value] }), skillSlot.Count, offset, limit);
                default: throw new ArgumentException(model);
            }
        }
    }
}
