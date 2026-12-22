using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SQLitePCL;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchB
{
    /// <summary>Phase 6이 쓰는 SQLite 세션 내부 접근 (Q/X·트랜잭션·Savepoint·backup). Phase 5 경로는 호출하지 않는다.</summary>
    public abstract partial class SqliteSessionBase
    {
        int savepointSeq;

        public ColdRow[] RawQuery(string sql, params object[] args) => Q(sql, args);
        public int RawExecute(string sql, params object[] args) => X(sql, args);
        public void RawBegin() => TxBegin();
        public void RawCommit() => TxCommit();
        public void RawRollback() => TxRollback();

        /// <summary>SAVEPOINT 이름은 내부에서만 만든다 (SQL 문자열 입력을 받지 않는다). 열린 틱 안에서만 허용한다.</summary>
        public string SavepointBegin()
        {
            if (!InTick) throw new InvalidOperationException("Savepoint는 열린 틱 안에서만 만들 수 있음");
            string name = "sp_c6_" + (++savepointSeq);
            X("SAVEPOINT " + name);
            return name;
        }

        public void SavepointRollbackTo(string name) { RequireSavepointName(name); X("ROLLBACK TO " + name); }
        public void SavepointRelease(string name) { RequireSavepointName(name); X("RELEASE " + name); }

        static void RequireSavepointName(string name)
        {
            if (name == null || !name.StartsWith("sp_c6_", StringComparison.Ordinal) || name.Skip(6).Any(c => !char.IsDigit(c))) throw new ArgumentException("내부에서 만든 Savepoint 이름만 허용");
        }

        /// <summary>현재 커밋된 :memory: 상태를 독립 :memory: 핸들로 backup한다 (열린 쓰기 트랜잭션이 없어야 함).</summary>
        public sqlite3 SnapshotToMemory(out long bytes)
        {
            if (InTick) throw new InvalidOperationException("열린 트랜잭션에서는 backup할 수 없음");
            int rc = raw.sqlite3_open_v2(":memory:", out sqlite3 target, raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE, null);
            if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"스냅샷 DB 열기 실패 (rc={rc})");
            try { CopyDatabase(Db.Handle, target); }
            catch { raw.sqlite3_close_v2(target); throw; }
            bytes = Db.ExecuteScalar<long>("PRAGMA page_count") * Db.ExecuteScalar<long>("PRAGMA page_size");
            return target;
        }

        /// <summary>스냅샷을 이 세션의 :memory: 연결로 복원한다. 연결·준비된 Statement·FK·인덱스는 그대로 유지된다.</summary>
        public void RestoreFromSnapshot(sqlite3 snapshot)
        {
            if (InTick) throw new InvalidOperationException("열린 트랜잭션에서는 복원할 수 없음");
            CopyDatabase(snapshot, Db.Handle);
            if (Db.ExecuteScalar<long>("PRAGMA foreign_keys") != 1) Db.Execute("PRAGMA foreign_keys = ON");
        }

        public void BackupToFile(string path)
        {
            if (InTick) throw new InvalidOperationException("열린 트랜잭션에서는 backup할 수 없음");
            // Never overwrite an existing database, including a published source.
            using (var reserved = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            int rc = raw.sqlite3_open_v2(path, out sqlite3 file, raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE, null);
            try
            {
                if (rc != raw.SQLITE_OK) throw new InvalidOperationException($"파일 열기 실패 (rc={rc})");
                CopyDatabase(Db.Handle, file);
                // 세션 전용 I1 인덱스는 저장 이미지에 두지 않는다 (불러올 때 세션이 다시 만든다).
                if (raw.sqlite3_exec(file, $"DROP INDEX {Sql.IndexName}", out string error) != raw.SQLITE_OK) throw new InvalidOperationException("인덱스 제거 실패: " + error);
            }
            finally { raw.sqlite3_close_v2(file); }
        }

        public string IndexNameInUse => Sql.IndexName;
    }
}

namespace SQLiteMemoryEngine.ResearchC
{
    /// <summary>
    /// 커밋된 이력 방식 하나. 체크포인트 Payload의 의미(스냅샷/전이)는 방식이 정한다.
    /// Runner가 BeginTurn → (BeginTick…CommitTick) → EndTurn 순서로 부르며, Move는 Cursor를 바꾸기 전에 실제 상태를 적용한다.
    /// </summary>
    public abstract class HistoryStrategy : IDisposable
    {
        public abstract string Name { get; }
        public HotPathSession Session { get; protected set; }
        public abstract bool Supports(HotPathSession s);
        public virtual void Attach(HotPathSession s) { Session = s; }
        public abstract object Baseline(out long bytes);
        public virtual void BeginTurn() { }
        public virtual void BeforeCommand(in TraceCommand command) { }
        public virtual void AfterCommand(in TraceCommand command, HotResult result) { }
        public virtual void BeforeCommit() { }
        public virtual void AbortTurn() { }
        public abstract object EndTurn(out long bytes);
        public abstract void Move(IReadOnlyList<Checkpoint> cps, int from, int to);
        public virtual void Prune(CheckpointHistory h) { }
        public virtual void Release(object payload) { }
        public virtual void Dispose() { }
        /// <summary>검증용 실제 상태 해시를 위해 현재 세션을 내보낸다 (측정 밖).</summary>
        public CanonicalDataSet Export(string scratch) => Session.ExportState(scratch);
    }

    /// <summary>C# Deep Copy: 체크포인트마다 Runtime 전체 불변 복제를 보관하고, 복원은 복제본에서 새 세션을 재구성해 교체한다.</summary>
    public sealed class DeepCopyStrategy : HistoryStrategy
    {
        string scratch;
        public override string Name => "CSharpDeepCopy";
        public DeepCopyStrategy(string scratchDirectory) { scratch = scratchDirectory; }
        public override bool Supports(HotPathSession s) => s is CollectionSession || s is OptimizedCollectionSession;

        object Snap(out long bytes)
        {
            var d = Session.ExportState(scratch);
            var rt = CanonicalClone.Runtime(d.Runtime);
            bytes = -1; // 관리 객체 그래프의 실제 바이트는 Unity Mono에서 측정할 수 없음 → 호출자가 Unavailable로 기록
            return new CanonicalDataSet(d.Complexity, d.Master, rt);
        }

        public override object Baseline(out long bytes) => Snap(out bytes);
        public override object EndTurn(out long bytes) => Snap(out bytes);

        public override void Move(IReadOnlyList<Checkpoint> cps, int from, int to)
        {
            var snap = (CanonicalDataSet)cps[to].Payload;
            var fresh = new CanonicalDataSet(snap.Complexity, snap.Master, CanonicalClone.Runtime(snap.Runtime));
            HotPathSession next = Session is OptimizedCollectionSession ? (HotPathSession)new OptimizedCollectionSession(fresh) : new CollectionSession(fresh);
            var old = Session; Session = next; old.Dispose();
        }
    }

    /// <summary>SQLite Snapshot: 커밋 직후 sqlite3_backup으로 독립 :memory: 이미지(Master·인덱스 포함)를 만들고, 복원은 같은 연결에 backup한다.</summary>
    public sealed class SqliteSnapshotStrategy : HistoryStrategy
    {
        sealed class Snap { public sqlite3 Handle; public long Bytes; }
        public override string Name => "SQLiteSnapshot";
        SqliteSessionBase Db => (SqliteSessionBase)Session;
        public override bool Supports(HotPathSession s) => s is SqliteSessionBase;
        object Take(out long bytes) { var h = Db.SnapshotToMemory(out bytes); return new Snap { Handle = h, Bytes = bytes }; }
        public override object Baseline(out long bytes) => Take(out bytes);
        public override object EndTurn(out long bytes) => Take(out bytes);
        public override void Move(IReadOnlyList<Checkpoint> cps, int from, int to) => Db.RestoreFromSnapshot(((Snap)cps[to].Payload).Handle);
        public override void Release(object payload) { if (payload is Snap s && s.Handle != null) { raw.sqlite3_close_v2(s.Handle); s.Handle = null; } }
    }

    /// <summary>
    /// SQLite Change Log: 세션 전용 TEMP 트리거가 실제 UPDATE/INSERT/DELETE의 행(rowid)과 before/after 이미지를 TEMP 테이블에 기록한다.
    /// Undo는 역순으로 before를, Redo는 정방향으로 after를 같은 트랜잭션 안에서 적용한다 (적용 중에는 트리거 기록을 끈다).
    /// </summary>
    public sealed class SqliteChangeLogStrategy : HistoryStrategy
    {
        readonly Dictionary<string, string[]> tables = new Dictionary<string, string[]>();
        long recordedFrom;
        public override string Name => "SQLiteChangeLog";
        SqliteSessionBase Db => (SqliteSessionBase)Session;
        public override bool Supports(HotPathSession s) => s is SqliteSessionBase;

        static readonly string[] RuntimeTables =
        {
            "v2_entity_state", "v2_transform_state", "v2_world_state", "v2_inventory_entry", "v2_status_instance", "v2_equipment_state",
            "v2_skill_state", "v2_quest_state", "v2_entity_relation", "v2_party_member", "v2_entity_attribute", "v2_entities",
        };

        public override void Attach(HotPathSession s)
        {
            base.Attach(s);
            var db = Db;
            db.RawExecute("CREATE TEMP TABLE _clog(seq INTEGER PRIMARY KEY AUTOINCREMENT, tbl TEXT NOT NULL, op INTEGER NOT NULL, rid INTEGER NOT NULL)");
            db.RawExecute("CREATE TEMP TABLE _ctl(rec INTEGER NOT NULL)");
            db.RawExecute("INSERT INTO _ctl VALUES (1)");
            foreach (string t in RuntimeTables)
            {
                if (db.RawQuery("SELECT count(*) AS A FROM sqlite_schema WHERE type='table' AND name=?1", t)[0].A == 0) continue;
                var cols = db.RawQuery($"SELECT name AS S FROM pragma_table_info('{t}')").Select(r => r.S).ToArray();
                tables[t] = cols;
                string colList = string.Join(",", cols);
                db.RawExecute($"CREATE TEMP TABLE _o_{t}(seq INTEGER PRIMARY KEY, rid INTEGER, {colList})");
                db.RawExecute($"CREATE TEMP TABLE _n_{t}(seq INTEGER PRIMARY KEY, rid INTEGER, {colList})");
                string oldVals = string.Join(",", cols.Select(c => "old." + c)), newVals = string.Join(",", cols.Select(c => "new." + c));
                db.RawExecute($"CREATE TEMP TRIGGER _ai_{t} AFTER INSERT ON main.{t} WHEN (SELECT rec FROM _ctl)=1 BEGIN INSERT INTO _clog(tbl,op,rid) VALUES('{t}',1,new.rowid); INSERT INTO _n_{t} VALUES((SELECT max(seq) FROM _clog),new.rowid,{newVals}); END");
                db.RawExecute($"CREATE TEMP TRIGGER _au_{t} AFTER UPDATE ON main.{t} WHEN (SELECT rec FROM _ctl)=1 BEGIN INSERT INTO _clog(tbl,op,rid) VALUES('{t}',2,old.rowid); INSERT INTO _o_{t} VALUES((SELECT max(seq) FROM _clog),old.rowid,{oldVals}); INSERT INTO _n_{t} VALUES((SELECT max(seq) FROM _clog),new.rowid,{newVals}); END");
                db.RawExecute($"CREATE TEMP TRIGGER _ad_{t} AFTER DELETE ON main.{t} WHEN (SELECT rec FROM _ctl)=1 BEGIN INSERT INTO _clog(tbl,op,rid) VALUES('{t}',3,old.rowid); INSERT INTO _o_{t} VALUES((SELECT max(seq) FROM _clog),old.rowid,{oldVals}); END");
            }
            if (tables.Count == 0) throw new InvalidOperationException("기록할 Runtime 테이블이 없음");
            recordedFrom = MaxSeq();
        }

        long MaxSeq() => Db.RawQuery("SELECT COALESCE(max(seq),0) AS A FROM _clog")[0].A.Value;

        public override object Baseline(out long bytes) { bytes = 0; return new long[] { 0, 0 }; }

        public override void BeginTurn() { recordedFrom = MaxSeq(); }

        public override object EndTurn(out long bytes)
        {
            long to = MaxSeq();
            bytes = -1; // 실제 보존 바이트는 측정 밖 HistoryBytes()에서 계산
            return new long[] { recordedFrom + 1, to };
        }

        /// <summary>검증·보고용(측정 밖): 이 전이에 보존된 before/after 이미지의 실제 값 바이트 합.</summary>
        public long HistoryBytes(object payload)
        {
            var r = (long[])payload; long sum = 0;
            foreach (var kv in tables)
            {
                string expr = string.Join("+", kv.Value.Select(c => $"length(CAST({c} AS BLOB))"));
                foreach (string side in new[] { "_o_", "_n_" })
                    sum += Db.RawQuery($"SELECT COALESCE(SUM({expr}),0) AS A FROM {side}{kv.Key} WHERE seq BETWEEN ?1 AND ?2", r[0], r[1])[0].A.Value;
            }
            return sum + (r[1] - r[0] + 1) * 24;
        }

        public override void Move(IReadOnlyList<Checkpoint> cps, int from, int to)
        {
            var db = Db;
            db.RawBegin();
            try
            {
                db.RawExecute("PRAGMA defer_foreign_keys=ON");
                db.RawExecute("UPDATE _ctl SET rec=0");
                if (to < from)
                    for (int i = from; i > to; i--) Apply((long[])cps[i].Payload, undo: true);
                else
                    for (int i = from + 1; i <= to; i++) Apply((long[])cps[i].Payload, undo: false);
                db.RawExecute("UPDATE _ctl SET rec=1");
                db.RawCommit();
            }
            catch { db.RawRollback(); throw; }
        }

        void Apply(long[] range, bool undo)
        {
            if (range[1] < range[0]) return;
            var db = Db;
            var rows = db.RawQuery($"SELECT seq AS A, tbl AS S, op AS B, rid AS C FROM _clog WHERE seq BETWEEN ?1 AND ?2 ORDER BY seq {(undo ? "DESC" : "ASC")}", range[0], range[1]);
            foreach (var r in rows)
            {
                string t = r.S; int op = (int)r.B.Value; long seq = r.A.Value, rid = r.C.Value;
                string cols = string.Join(",", tables[t]);
                bool remove = undo ? op == 1 : op == 3;
                if (remove) { if (db.RawExecute($"DELETE FROM {t} WHERE rowid=?1", rid) != 1) throw new InvalidOperationException($"{t} rowid {rid} 삭제 대상 없음"); }
                else if (db.RawExecute($"INSERT OR REPLACE INTO {t}(rowid,{cols}) SELECT rid,{cols} FROM {(undo ? "_o_" : "_n_")}{t} WHERE seq=?1", seq) != 1)
                    throw new InvalidOperationException($"{t} seq {seq} 이미지 적용 실패");
            }
        }

        public override void Prune(CheckpointHistory h)
        {
            long low = ((long[])h[0].Payload)[1], high = ((long[])h[h.Count - 1].Payload)[1];
            var clauses = new List<string> { $"seq <= {low}", $"seq > {high}" };
            for (int i = 1; i < h.Count; i++) // 폐기된 분기가 남긴 구간
            {
                long gapFrom = ((long[])h[i - 1].Payload)[1] + 1, gapTo = ((long[])h[i].Payload)[0] - 1;
                if (gapTo >= gapFrom) clauses.Add($"(seq BETWEEN {gapFrom} AND {gapTo})");
            }
            DeleteWhere(string.Join(" OR ", clauses));
        }

        void DeleteWhere(string predicate)
        {
            var db = Db;
            db.RawExecute("UPDATE _ctl SET rec=0");
            try
            {
                db.RawExecute($"DELETE FROM _clog WHERE {predicate}");
                foreach (string t in tables.Keys) { db.RawExecute($"DELETE FROM _o_{t} WHERE {predicate}"); db.RawExecute($"DELETE FROM _n_{t} WHERE {predicate}"); }
            }
            finally { db.RawExecute("UPDATE _ctl SET rec=1"); }
        }
    }

    /// <summary>Savepoint/Transaction 계열은 이력이 없으므로 Runner를 쓰지 않는다 (미커밋 범위 전용). 전략 이름 목록을 한곳에 둔다.</summary>
    public static class StrategyCatalog
    {
        public static readonly string[] Uncommitted = { "SQLiteSavepoint", "LiteDbTransaction", "CSharpJournal" };
        public static readonly string[] History = { "CSharpDeepCopy", "SQLiteSnapshot", "SQLiteChangeLog", "LiteDbHistory", "CSharpCommand", "CSharpDelta" };
        public static readonly string[] NotImplemented = Array.Empty<string>();

        public static HistoryStrategy Create(string name, string scratch)
        {
            switch (name)
            {
                case "CSharpDeepCopy": return new DeepCopyStrategy(scratch);
                case "SQLiteSnapshot": return new SqliteSnapshotStrategy();
                case "SQLiteChangeLog": return new SqliteChangeLogStrategy();
                case "LiteDbHistory": return new LiteDbHistoryStrategy();
                case "CSharpCommand": return new CollectionHistoryStrategy(scratch, true);
                case "CSharpDelta": return new CollectionHistoryStrategy(scratch, false);
                default: throw new NotSupportedException(name + " 미구현");
            }
        }
    }
}
