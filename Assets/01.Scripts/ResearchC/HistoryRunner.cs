using System;
using System.Collections.Generic;
using System.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchC
{
    public struct TurnOutcome
    {
        public bool Committed; public string Error; public ulong Prng; public long CheckpointId;
        public int Dropped, Evicted;
    }

    /// <summary>
    /// 이력 방식 하나 + CheckpointHistory + 세션을 묶어 C 전용 턴을 실행한다.
    /// 성공 턴만 체크포인트를 만든다. 턴이 실패하면 실제 트랜잭션이 복구되고 Cursor·Redo·ID는 그대로다.
    /// 이력 기록 단계에서 실패하면 세션을 무효화(Poisoned)해서 부분 커밋 상태로 계속 실행하지 않는다.
    /// </summary>
    public sealed class HistoryRunner : IDisposable
    {
        public HistoryStrategy Strategy { get; }
        public CheckpointHistory History { get; }
        public HotPathSession Session => Strategy.Session;
        public bool Poisoned { get; private set; }
        readonly HotResult result = new HotResult();

        public HistoryRunner(HistoryStrategy strategy, HotPathSession session, int depth)
        {
            Strategy = strategy; History = new CheckpointHistory(depth);
            if (!strategy.Supports(session)) throw new NotSupportedException($"{strategy.Name}은(는) {session.Engine}/{session.Shape}를 지원하지 않음");
            strategy.Attach(session);
        }

        /// <summary>저장에서 복원한 이력으로 이어서 실행한다. 세션은 Cursor 체크포인트의 상태여야 한다 (호출자가 해시로 확인).</summary>
        public HistoryRunner(HistoryStrategy strategy, HotPathSession session, CheckpointHistory history)
        {
            Strategy = strategy; History = history;
            if (!strategy.Supports(session)) throw new NotSupportedException($"{strategy.Name}은(는) {session.Engine}/{session.Shape}를 지원하지 않음");
            strategy.Attach(session);
        }

        static void Fill(Checkpoint cp, HotPathSession s)
        {
            var w = WorldTurn.Read(s);
            cp.Turn = w.Turn; cp.Tick = w.Tick; cp.Random = w.Random;
        }

        public Checkpoint Initialize()
        {
            var payload = Strategy.Baseline(out long bytes);
            var w = WorldTurn.Read(Session);
            return History.Initialize(w.Turn, w.Tick, w.Random, null, payload, bytes);
        }

        void RequireUsable() { if (Poisoned) throw new InvalidOperationException("이력 기록 실패로 무효화된 세션"); }

        /// <summary>한 턴: BeginTick → 명령 → World 진행 → CommitTick. results가 있으면 명령별 결과를 평면 배열로 추가한다.</summary>
        public TurnOutcome RunTurn(IReadOnlyList<TraceCommand> commands, string traceHash, List<int[]> results = null, int forceFailAfter = -1,
            IReadOnlyList<int> expectedStatuses = null)
        {
            RequireUsable();
            var outcome = new TurnOutcome();
            var s = Session;
            if (s.InTick) return new TurnOutcome { Error = "열린 틱에서 새 이력 턴을 시작할 수 없음" };
            if (expectedStatuses != null && expectedStatuses.Count != commands.Count)
                throw new ArgumentException("기대 상태 수와 명령 수 불일치", nameof(expectedStatuses));
            if (TraceRunner.Hash(commands) != traceHash)
                return new TurnOutcome { Error = "TraceHash와 실제 명령 입력 불일치" };
            if (History.Count == 0) throw new InvalidOperationException("이력을 먼저 초기화해야 함");
            var local = results == null ? null : new List<int[]>();
            var statuses = new int[commands.Count];
            try
            {
                Strategy.BeginTurn();
                s.BeginTick();
                for (int i = 0; i < commands.Count; i++)
                {
                    if (i == forceFailAfter) throw new ForcedFailureException("C 턴 강제 실패");
                    Strategy.BeforeCommand(commands[i]);
                    TraceRunner.Run(s, commands[i], result);
                    RequireResult(commands[i], result.Status, expectedStatuses == null ? (int?)null : expectedStatuses[i]);
                    statuses[i] = result.Status;
                    Strategy.AfterCommand(commands[i], result);
                    if (local != null) { var tmp = new List<int>(); result.AppendTo(tmp); local.Add(tmp.ToArray()); }
                }
                if (forceFailAfter == commands.Count) throw new ForcedFailureException("C 턴 커밋 직전 강제 실패");
                Strategy.BeforeCommit();
                outcome.Prng = WorldTurn.Advance(s);
                s.CommitTick();
            }
            catch (Exception ex)
            {
                try { s.RollbackTick(); Strategy.AbortTurn(); }
                catch (Exception cleanup) { Poisoned = true; outcome.Error = cleanup.Message; return outcome; }
                outcome.Error = ex.GetType().Name + ": " + ex.Message;
                return outcome;
            }
            try
            {
                var payload = Strategy.EndTurn(out long bytes);
                var cp = new Checkpoint { CommandCount = commands.Count, TraceHash = traceHash, Payload = payload, PayloadBytes = bytes,
                    Commands = commands.ToArray(), ExpectedStatuses = statuses };
                Fill(cp, s);
                var before = History.All.ToList();
                outcome.Dropped = History.Commit(cp, out outcome.Evicted);
                foreach (var gone in before.Except(History.All)) Strategy.Release(gone.Payload);
                Strategy.Prune(History);
                outcome.CheckpointId = cp.Id;
            }
            catch (Exception ex)
            {
                Poisoned = true;
                outcome.Error = "이력 기록 실패(세션 무효화): " + ex.GetType().Name + ": " + ex.Message;
                return outcome;
            }
            if (results != null) results.AddRange(local);
            outcome.Committed = true;
            return outcome;
        }

        /// <summary>Portable history save captures the real state at a retained checkpoint
        /// and restores the original cursor even if capture fails.</summary>
        public CanonicalDataSet ExportCheckpoint(Checkpoint checkpoint, string scratch)
        {
            RequireUsable();
            if (Session.InTick) throw new InvalidOperationException("열린 틱에서 이력 저장 불가");
            if (History.IndexOf(checkpoint.Id) < 0) throw new InvalidOperationException("체크포인트가 현재 이력에 없음");
            long original = History.Current.Id;
            try
            {
                if (original != checkpoint.Id && Restore(checkpoint.Id) != MoveResult.Ok)
                    throw new InvalidOperationException("저장 대상 이력 복구 실패");
                return Session.ExportState(scratch);
            }
            finally
            {
                if (History.Current.Id != original && Restore(original) != MoveResult.Ok)
                    throw new InvalidOperationException("저장 후 원래 커서 복구 실패");
            }
        }

        internal static void RequireResult(in TraceCommand command, int status, int? expected)
        {
            // Explicit fixture expectations may describe a no-op. Unexpected failures abort the owning turn.
            bool success = command.IsCold ? status == ColdCode.Ok :
                status == HotCode.Ok || (command.Hot.Op == HotOp.H06 && status == HotCode.Expired);
            if (expected.HasValue ? status != expected.Value : !success)
                throw new InvalidOperationException($"{command.Name}: 예상하지 않은 상태 {status}");
        }

        public MoveResult Undo() { RequireUsable(); return History.Undo(Session.InTick, (f, t) => Strategy.Move(History.All, f, t)); }
        public MoveResult Redo() { RequireUsable(); return History.Redo(Session.InTick, (f, t) => Strategy.Move(History.All, f, t)); }

        public MoveResult Restore(long checkpointId)
        {
            RequireUsable();
            int idx = History.IndexOf(checkpointId);
            return idx < 0 ? MoveResult.NotAvailable : History.MoveTo(idx, Session.InTick, (f, t) => Strategy.Move(History.All, f, t));
        }

        public void Dispose()
        {
            foreach (var cp in History.All) Strategy.Release(cp.Payload);
            Strategy.Dispose();
            Strategy.Session?.Dispose();
        }
    }
}
