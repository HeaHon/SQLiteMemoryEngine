using System;
using SQLiteMemoryEngine.ResearchData.Storage;
using System.Collections.Generic;
using System.Linq;
using LiteDB;
using SQLite;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchA
{
    /// <summary>
    /// A-01: 검증된 발행 DB에서 Master 12개 모델 전체를 typed 불변 MasterData로 적재한다.
    /// 기존 SqliteNativeLoader/SqliteOrmLoader/LiteDbLoader에 fetch strategy만 주입하고, MasterData 생성(복사·불변화)까지 측정 구간에 포함한다.
    /// V1 BulkLoadRegistry는 건드리지 않는다.
    /// </summary>
    public sealed class MasterLoader : IDataLoader<MasterData>
    {
        readonly string engine; readonly IDataLoader<MasterDataInput> inner;
        public string FormatName { get; }

        public MasterLoader(string engine, DataShape shape)
        {
            this.engine = engine; FormatName = $"{engine}/{shape} Master";
            bool doc = shape == DataShape.Document;
            if (engine == "SQLiteNative") inner = new SqliteNativeLoader<MasterDataInput>((c, input) => FetchNative(c, input, doc));
            else if (engine == "SQLiteORM") inner = new SqliteOrmLoader<MasterDataInput>((db, input) => FetchOrm(db, input, doc));
            else if (engine == "LiteDB") inner = new LiteDbLoader<MasterDataInput>(FetchLite);
            else throw new ArgumentException("알 수 없는 엔진 " + engine);
        }

        public MasterData LoadData(string filePath) => new MasterData(inner.LoadData(filePath));

        static void FetchNative(SqliteNativeConnection conn, MasterDataInput input, bool doc)
        {
            foreach (var t in MTables.All)
            {
                var cols = t.Cols; Exception error = null;
                bool ok = conn.ExecuteQuery(MSql.LoadSql(doc, t), s =>
                {
                    if (error != null) return;
                    try
                    {
                        var cells = new object[cols.Length];
                        for (int k = 0; k < cols.Length; k++)
                        {
                            int type = SqliteNativeConnection.GetColumnType(s, k);
                            if (cols[k].Type == MType.Text) cells[k] = type == 3 ? SqliteNativeConnection.GetString(s, k) : throw new InvalidOperationException($"{t.Name}.{cols[k].Name}: TEXT 아님 ({type})");
                            else cells[k] = type == 1 ? MSql.Cell(SqliteNativeConnection.GetLong(s, k), cols[k].Type, t.Name + "." + cols[k].Name) : throw new InvalidOperationException($"{t.Name}.{cols[k].Name}: INTEGER 아님 ({type})");
                        }
                        t.Add(input, cells);
                    }
                    catch (Exception ex) { error = ex; }
                });
                if (error != null) throw error;
                if (!ok) throw new InvalidOperationException($"{t.Name} 적재 실패: {conn.LastError}");
            }
        }

        static void FetchOrm(SQLiteConnection db, MasterDataInput input, bool doc)
        {
            foreach (var t in MTables.All)
                foreach (var w in db.Query<MWide>(MSql.LoadSql(doc, t)))
                {
                    var cells = new object[t.Cols.Length];
                    for (int k = 0; k < cells.Length; k++)
                    {
                        if (t.Cols[k].Type == MType.Text) cells[k] = w.S(k) ?? throw new InvalidOperationException($"{t.Name}.{t.Cols[k].Name}: NULL");
                        else cells[k] = MSql.Cell(w.I(k) ?? throw new InvalidOperationException($"{t.Name}.{t.Cols[k].Name}: NULL"), t.Cols[k].Type, t.Name + "." + t.Cols[k].Name);
                    }
                    t.Add(input, cells);
                }
        }

        static void FetchLite(LiteDatabase db, MasterDataInput input)
        {
            foreach (var t in MTables.All)
                foreach (var d in db.GetCollection(t.Name).FindAll())
                    t.Add(input, t.Cols.Select(c => LiteDbBackend.Get(d, t, c)).ToArray());
        }
    }

    /// <summary>적재 결과 대조(측정 밖): 모델별 건수·비활성 빈 모델·MasterHashV1·기존 Validator.</summary>
    public static class MasterLoadCheck
    {
        public static List<string> Verify(MasterData loaded, CanonicalDataSet reference, out string hash)
        {
            var errors = new List<string>();
            hash = null;
            if (loaded == null) { errors.Add("적재 결과 null"); return errors; }
            var want = MasterHash.Counts(reference.Master); var got = MasterHash.Counts(loaded);
            foreach (var kv in want) if (got[kv.Key] != kv.Value) errors.Add($"{kv.Key}: 건수 {got[kv.Key]} ≠ {kv.Value}");
            foreach (var n in MasterHash.InactiveNotEmpty(loaded, reference.Complexity)) errors.Add($"비활성 모델 {n}에 행 존재");
            foreach (var t in MTables.All)   // 모든 키 집합과 모든 필드를 행 단위로 대조 (해시가 틀어졌을 때 위치를 알려 준다)
            {
                var a = t.Rows(reference.Master).Select(Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
                var b = t.Rows(loaded).Select(Key).OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (!a.SequenceEqual(b)) errors.Add($"{t.Name}: 키/필드 집합 불일치");
            }
            hash = MasterHash.Compute(reference.Complexity, loaded);
            string wantHash = MasterHash.Compute(reference.Complexity, reference.Master);
            if (hash != wantHash) errors.Add($"MasterHashV1 {hash} ≠ {wantHash}");
            var issues = CanonicalStateValidator.Validate(new CanonicalDataSet(reference.Complexity, loaded, reference.Runtime));
            if (issues.Count > 0) errors.Add($"Validator {issues.Count}건: {issues[0]}");
            return errors;
        }

        static string Key(object[] cells) => string.Join("|", cells.Select(c => c is string s ? "s" + s.Length + ":" + s : c.ToString()));
    }
}
