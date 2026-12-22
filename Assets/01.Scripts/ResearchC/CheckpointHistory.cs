using System;
using System.Collections.Generic;
using SQLiteMemoryEngine.ResearchB;

namespace SQLiteMemoryEngine.ResearchC
{
    /// <summary>체크포인트 하나. Payload는 전략별 불투명 데이터(스냅샷이면 해당 상태, 변경 이력이면 부모→이 체크포인트 전이).</summary>
    public sealed class Checkpoint
    {
        public long Id, ParentId;          // ParentId 0 = 부모 없음
        public int Turn; public long Tick;
        public int CommandCount; public string TraceHash;
        public string StateHash;           // 검증 시에만 채운다 (측정 중간점은 null = 미검증)
        public ulong Random;
        public TraceCommand[] Commands = Array.Empty<TraceCommand>();
        public int[] ExpectedStatuses = Array.Empty<int>();
        public object Payload;
        public long PayloadBytes;
    }

    public enum MoveResult { Ok, NotAvailable, Rejected }

    /// <summary>
    /// 깊이 D의 선형 이력. 최대 D개 전이·D+1개 상태를 유지하고, 새 턴을 Undo 상태에서 커밋하면 Redo 구간을 폐기한다.
    /// 상태 전이는 apply 콜백이 성공한 뒤에만 Cursor를 바꾼다. 열린 트랜잭션(inTick)이면 이동·저장을 거부한다.
    /// </summary>
    public sealed class CheckpointHistory
    {
        readonly List<Checkpoint> list = new List<Checkpoint>();
        long nextId = 1;
        public int Depth { get; }
        public int Cursor { get; private set; }
        public long NextCheckpointId => nextId;
        public int Count => list.Count;
        public Checkpoint Current => list[Cursor];
        public Checkpoint this[int index] => list[index];
        public IReadOnlyList<Checkpoint> All => list;
        public bool CanUndo => Cursor > 0;
        public bool CanRedo => Cursor < list.Count - 1;

        public CheckpointHistory(int depth)
        {
            if (depth < 1) throw new ArgumentOutOfRangeException(nameof(depth), "HistoryDepth는 1 이상");
            Depth = depth;
        }

        /// <summary>저장 파일에서 복원할 때 쓴다. 호출 전에 검증된 목록·Cursor·NextId만 받는다.</summary>
        public static CheckpointHistory Restore(int depth, IEnumerable<Checkpoint> items, int cursor, long nextId)
        {
            var h = new CheckpointHistory(depth);
            h.list.AddRange(items);
            if (h.list.Count == 0 || h.list.Count > depth + 1 || cursor < 0 || cursor >= h.list.Count) throw new ArgumentException("이력 개수·Cursor 불일치");
            for (int i = 0; i < h.list.Count; i++)
            {
                long expectedParent = i == 0 ? h.list[0].ParentId : h.list[i - 1].Id;
                if (h.list[i].Id <= 0 || h.list[i].ParentId < 0 || h.list[i].ParentId >= h.list[i].Id ||
                    (i > 0 && (h.list[i].ParentId != expectedParent || h.list[i].Id <= h.list[i - 1].Id))) throw new ArgumentException($"체크포인트 {i}의 부모/ID 연결 불일치");
            }
            if (nextId <= h.list[h.list.Count - 1].Id) throw new ArgumentException("NextCheckpointId가 최신 ID보다 커야 함");
            h.Cursor = cursor; h.nextId = nextId;
            return h;
        }

        public Checkpoint Initialize(int turn, long tick, ulong random, string stateHash, object payload, long bytes)
        {
            if (list.Count != 0) throw new InvalidOperationException("이미 초기화됨");
            var cp = new Checkpoint { Id = nextId++, ParentId = 0, Turn = turn, Tick = tick, Random = random, StateHash = stateHash, Payload = payload, PayloadBytes = bytes, TraceHash = "", CommandCount = 0 };
            list.Add(cp); Cursor = 0;
            return cp;
        }

        /// <summary>성공한 턴을 새 체크포인트로 발행한다. 현재가 최신이 아니면 Redo 구간을 먼저 폐기한다. 반환: 폐기된 Redo 수.</summary>
        public int Commit(Checkpoint next, out int evicted)
        {
            if (list.Count == 0) throw new InvalidOperationException("초기화되지 않음");
            int dropped = list.Count - 1 - Cursor;
            if (dropped > 0) list.RemoveRange(Cursor + 1, dropped);
            next.Id = nextId++; next.ParentId = list[Cursor].Id;
            list.Add(next);
            evicted = 0;
            while (list.Count > Depth + 1) { list.RemoveAt(0); evicted++; }
            Cursor = list.Count - 1;
            return dropped;
        }

        public int IndexOf(long checkpointId)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Id == checkpointId) return i;
            return -1;
        }

        internal void RestoreIdentifiers(IReadOnlyList<Checkpoint> saved, long nextCheckpointId)
        {
            if (saved.Count == 0 || saved.Count != list.Count || nextCheckpointId <= saved[saved.Count - 1].Id)
                throw new ArgumentException("저장 이력 ID 불일치");
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Id = saved[i].Id;
                list[i].ParentId = saved[i].ParentId;
                list[i].StateHash = saved[i].StateHash;
                list[i].CommandCount = saved[i].CommandCount;
                list[i].TraceHash = saved[i].TraceHash;
                list[i].Commands = (TraceCommand[])saved[i].Commands.Clone();
                list[i].ExpectedStatuses = (int[])saved[i].ExpectedStatuses.Clone();
            }
            nextId = nextCheckpointId;
        }

        /// <summary>목표 위치로 이동한다. apply(from,to)가 예외 없이 끝나야 Cursor가 바뀐다.</summary>
        public MoveResult MoveTo(int target, bool inTick, Action<int, int> apply)
        {
            if (inTick) return MoveResult.Rejected;
            if (target < 0 || target >= list.Count || target == Cursor) return MoveResult.NotAvailable;
            apply(Cursor, target);
            Cursor = target;
            return MoveResult.Ok;
        }

        public MoveResult Undo(bool inTick, Action<int, int> apply) => Cursor == 0 && !inTick ? MoveResult.NotAvailable : MoveTo(Cursor - 1, inTick, apply);
        public MoveResult Redo(bool inTick, Action<int, int> apply) => !CanRedo && !inTick ? MoveResult.NotAvailable : MoveTo(Cursor + 1, inTick, apply);

        /// <summary>순수 C# 계약 자체 점검 (깊이 제한·경계·분기). 어긋나면 예외.</summary>
        public static void SelfTest()
        {
            void Need(bool ok, string what) { if (!ok) throw new InvalidOperationException("CheckpointHistory 자체 점검 실패: " + what); }
            var h = new CheckpointHistory(2);
            var c0 = h.Initialize(0, 0, 1, "h0", null, 0);
            Need(c0.Id == 1 && c0.ParentId == 0 && h.Cursor == 0, "초기");
            Need(h.Undo(false, (a, b) => { }) == MoveResult.NotAvailable, "초기 Undo");
            Need(h.Redo(false, (a, b) => { }) == MoveResult.NotAvailable, "최신 Redo");
            for (int t = 1; t <= 3; t++) { h.Commit(new Checkpoint { Turn = t }, out int ev); Need(ev == (t == 3 ? 1 : 0), "깊이 초과 제거 " + t); }
            Need(h.Count == 3 && h[0].Turn == 1 && h.Current.Id == 4 && h[1].ParentId == h[0].Id, "깊이 D=2는 상태 3개");
            Need(h.IndexOf(1) == -1, "제거된 ID 접근");
            Need(h.Undo(true, (a, b) => { }) == MoveResult.Rejected, "열린 트랜잭션 중 이동 거부");
            try { h.Undo(false, (a, b) => throw new InvalidOperationException("강제")); Need(false, "적용 실패는 예외"); } catch (InvalidOperationException) { }
            Need(h.Cursor == 2, "적용 실패 시 Cursor 불변");
            Need(h.Undo(false, (a, b) => { }) == MoveResult.Ok && h.Cursor == 1 && h.CanRedo, "Undo");
            int dropped = h.Commit(new Checkpoint { Turn = 9 }, out _);
            Need(dropped == 1 && h.Current.Id == 5 && !h.CanRedo && h.IndexOf(4) == -1, "분기 시 Redo 폐기·ID 비재사용");
        }
    }
}
