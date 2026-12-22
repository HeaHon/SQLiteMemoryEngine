using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchC;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>플레이 명령 한 번(= 논리 턴 하나)의 기록. 입력(TraceCommand)을 그대로 저장하므로 다른 엔진에 같은 명령을 재생할 수 있다.</summary>
    public sealed class PlayRecord
    {
        public long Seq, Tick, Turn; public string Label, Error, TraceHash; public bool Committed;
        public string Kind = "Turn"; public int ForceFailAfter = -1; public LoadedSave Loaded; public HotWorkload AtomicWorkload; public HotCommand AtomicCommand; public string CheckpointHash, ArtifactPath;
        public int[] Statuses; public List<int[]> Results = new List<int[]>(); public double TurnMs; public TraceCommand[] Commands; public string CommandText;
    }

    public struct EntityView { public int EntityId; public bool Found; public int Level, Hp, MaxHp, Mp, MaxMp, Attack, Defense; public bool Alive; public bool HasPos; public float X, Y; }

    /// <summary>
    /// 화면과 분리된 플레이 세션: 실제 HotPathSession(필요하면 HistoryRunner가 소유)에 typed 명령을 실행한다.
    /// 화면 값은 항상 이 세션의 반환값에서 읽는다. UI의 캐시나 전체 Canonical 복원본은 상태 원본이 아니다.
    /// 한 사용자 동작 = 한 턴(BeginTick … World 진행 … CommitTick). History가 켜지면 HistoryRunner.RunTurn이 같은 경계를 맡는다.
    /// </summary>
    public sealed class PlaySession : IDisposable
    {
        public const string TraceVersion = "SME.PlayTrace.v2";
        public readonly string Engine, Shape, Strategy; public readonly DataSetContext Dataset; public readonly ExperimentData Data;
        public readonly string SessionId = Guid.NewGuid().ToString("N").Substring(0, 8);
        public readonly ColdFixtureKeys Keys; public readonly int[] ActiveIds;
        public readonly List<PlayRecord> Trace = new List<PlayRecord>();
        public bool Disposed { get; private set; }
        public int Depth = 8;
        readonly CanonicalDataSet initial; HotPathSession session; HistoryRunner runner; long seq;
        readonly HotResult result = new HotResult();
        public HotPathSession Session => runner != null ? runner.Session : session;
        public HistoryRunner History => runner;
        public bool Poisoned => runner != null && runner.Poisoned;

        PlaySession(ExperimentData data, DataSetContext ds, string engine, string shape, string strategy, int active)
        {
            Data = data; Dataset = ds; Engine = engine; Shape = shape; Strategy = strategy ?? ""; initial = ds.Canonical;
            Keys = ColdFixtureKeys.Pick(initial);
            ActiveIds = initial.Runtime.Entities.Select(e => e.EntityId).OrderBy(x => x).Take(active).ToArray();
        }

        public static PlaySession Open(ExperimentData data, DataSetContext ds, string engine, string shape, string historyStrategy, int active = 16, int depth = 8)
        {
            var p = new PlaySession(data, ds, engine, shape, historyStrategy, active) { Depth = depth };
            try
            {
                if (!string.IsNullOrEmpty(historyStrategy) && !CExperiment.StrategySupports(historyStrategy, engine, shape)) throw new NotSupportedException($"{historyStrategy}/{engine}/{shape}");
                var s = EngineCatalog.Create(engine, shape, ds.Canonical, ds.PathOf);
                if (!string.IsNullOrEmpty(historyStrategy))
                {
                    p.runner = new HistoryRunner(StrategyCatalog.Create(historyStrategy, Path.Combine(data.Scratch, "export")), s, depth);
                    p.runner.Initialize();
                }
                else p.session = s;
            }
            catch { p.Dispose(); throw; }
            return p;
        }

        public WorldTurn.WorldInfo World => WorldTurn.Read(Session);
        public bool InTick => Session.InTick;

        static string Describe(TraceCommand c) => c.IsCold ? $"{c.Cold.Op}(e={c.Cold.EntityId},a={c.Cold.A},b={c.Cold.B},c={c.Cold.C},mode={c.Cold.Mode})" :
            $"{c.Hot.Op}(e={c.Hot.EntityId},key={c.Hot.Key},amt={c.Hot.Amount},x={c.Hot.X:R},y={c.Hot.Y:R})";

        /// <summary>한 턴을 실행하고 기록한다. 실패하면 트랜잭션이 복구되고 Tick/Turn은 변하지 않는다.</summary>
        public PlayRecord ExecuteTurn(string label, IReadOnlyList<TraceCommand> commands, int forceFailAfter = -1)
        {
            if (Disposed) throw new ObjectDisposedException(nameof(PlaySession));
            var cmds = commands.ToArray(); var w0 = World;
            var rec = new PlayRecord { Seq = ++seq, Label = label, Tick = w0.Tick, Turn = w0.Turn, Commands = cmds, ForceFailAfter = forceFailAfter, TraceHash = TraceRunner.Hash(cmds), CommandText = string.Join("; ", cmds.Select(Describe)) };
            var sw = Stopwatch.StartNew();
            if (runner != null)
            {
                var o = runner.RunTurn(cmds, rec.TraceHash, rec.Results, forceFailAfter);
                rec.Committed = o.Committed; rec.Error = o.Error;
            }
            else
            {
                var s = session; var results = rec.Results;
                if (s.InTick) { rec.Error = "열린 틱에서는 새 턴을 시작할 수 없음"; }
                else
                {
                    try
                    {
                        s.BeginTick();
                        for (int i = 0; i < cmds.Length; i++)
                        {
                            if (i == forceFailAfter) throw new ForcedFailureException("강제 실패");
                            TraceRunner.Run(s, cmds[i], result); var l = new List<int>(); result.AppendTo(l); results.Add(l.ToArray());
                            if (!HistoryRunnerOk(cmds[i], result.Status)) throw new InvalidOperationException($"{cmds[i].Name}: 예상하지 않은 상태 {result.Status}");
                        }
                        if (forceFailAfter == cmds.Length) throw new ForcedFailureException("커밋 직전 강제 실패");
                        WorldTurn.Advance(s); s.CommitTick(); rec.Committed = true;
                    }
                    catch (Exception ex) { try { s.RollbackTick(); } catch { } rec.Error = ex.GetType().Name + ": " + ex.Message; }
                }
            }
            rec.TurnMs = sw.Elapsed.TotalMilliseconds;
            rec.Statuses = rec.Results.Select(r => r.Length > 0 ? r[0] : -1).ToArray();
            Trace.Add(rec);
            return rec;
        }

        static bool HistoryRunnerOk(in TraceCommand c, int status) => c.IsCold ? status == ColdCode.Ok : status == HotCode.Ok || (c.Hot.Op == HotOp.H06 && status == HotCode.Expired);

        // ---------------- 편의 명령 (모두 TraceCommand로 정규화) ----------------

        public static TraceCommand Move(int id, float x, float y) { if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) throw new ArgumentException("좌표는 유한해야 함"); return TraceCommand.FromHot(HotOp.H03, id, 0, 0, x, y); }
        public static TraceCommand Damage(int id, int amount) { if (amount <= 0) throw new ArgumentException("피해량은 양수"); return TraceCommand.FromHot(HotOp.H02, id, 0, amount); }
        public static TraceCommand Cold(ColdOp op, int entity = 0, int a = 0, int b = 0, int c = 0, int mode = 0) => TraceCommand.FromCold(new ColdCommand { Op = op, EntityId = entity, A = a, B = b, C = c, Mode = mode });

        public EntityView Read(int entityId)
        {
            var s = Session; var r = new HotResult(); var v = new EntityView { EntityId = entityId };
            s.Execute(new HotCommand { Op = HotOp.H04, EntityId = entityId }, null, r);
            if (r.Status != HotCode.Ok) return v;
            v.Found = true; v.Level = r.V0; v.Hp = r.V1; v.MaxHp = r.V2; v.Mp = r.V3; v.MaxMp = r.V4; v.Attack = r.V5; v.Defense = r.V6; v.Alive = r.V7 != 0;
            v.HasPos = s.PeekPosition(entityId, out v.X, out v.Y);
            return v;
        }

        /// <summary>인벤토리 필터(C01 mode 1 = 전체) 결과 행 수와 첫 줄. 빈 결과도 그대로 반환한다.</summary>
        public int[] Inventory(int owner) { var r = new HotResult(); Session.ExecuteCold(new ColdCommand { Op = ColdOp.C01, EntityId = owner, A = 1 }, r); var l = new List<int>(); r.AppendTo(l); return l.ToArray(); }

        // ---------------- 이력 / 저장 ----------------

        public MoveResult Undo() => Navigate(false);
        public MoveResult Redo() => Navigate(true);
        MoveResult Navigate(bool redo)
        {
            var move = runner == null ? MoveResult.NotAvailable : redo ? runner.Redo() : runner.Undo();
            RecordAction(redo ? "Redo" : "Undo", move == MoveResult.Ok, move.ToString());
            return move;
        }
        PlayRecord RecordAction(string kind, bool ok, string detail = "")
        {
            var w = World;
            var rec = new PlayRecord { Seq = ++seq, Tick = w.Tick, Turn = w.Turn, Kind = kind, Label = kind, Committed = ok, Error = ok ? null : detail, CommandText = detail, TraceHash = Hashing.Sha256Text(kind + "|" + detail), Statuses = Array.Empty<int>() };
            Trace.Add(rec); return rec;
        }
        public void ManualBoundary(string kind)
        {
            if (runner != null) throw new InvalidOperationException("이력 전략은 RunTurn 경계를 사용");
            if (kind == "Begin") Session.BeginTick();
            else if (kind == "Commit") { WorldTurn.Advance(Session); Session.CommitTick(); }
            else if (kind == "Rollback") Session.RollbackTick();
            else throw new ArgumentException(kind);
            RecordAction(kind, true);
        }
        public PlayRecord AtomicHot(HotOp op)
        {
            if (InTick || runner != null) throw new InvalidOperationException("H08/H10은 열린 틱과 이력 전략 없이 자체 트랜잭션에서 실행");
            var workload = HotWorkload.Create(initial,op,0,4,2);
            var cmd = workload.Measure.First(c => c.Category == 0);
            return AtomicHotRun(workload,cmd);
        }
        PlayRecord AtomicHotRun(HotWorkload workload, HotCommand cmd)
        {
            var rec=RecordAction("AtomicHot",true,cmd.Op.ToString()); rec.AtomicWorkload=workload; rec.AtomicCommand=cmd;
            rec.TraceHash=Hashing.Sha256Text(cmd.Op+"|"+cmd.Category+"|"+cmd.EntityId+"|"+cmd.Key+"|"+cmd.Amount+"|"+cmd.BatchStart+"|"+string.Join(",",workload.BatchIds)+"|"+string.Join(",",workload.BatchX.Select(BitConverter.SingleToInt32Bits))+"|"+string.Join(",",workload.BatchY.Select(BitConverter.SingleToInt32Bits)));
            var sw=Stopwatch.StartNew(); Session.Execute(cmd,workload,result); var values=new List<int>(); result.AppendTo(values); rec.Results.Add(values.ToArray()); rec.Statuses=new[]{result.Status}; rec.Committed=result.Status==HotCode.Ok; rec.TurnMs=sw.Elapsed.TotalMilliseconds; return rec;
        }
        public PlayRecord ManualCommand(string label, TraceCommand[] commands)
        {
            if (!InTick || runner != null) throw new InvalidOperationException("수동 틱 필요");
            var rec = RecordAction("Manual", true);
            rec.Label = label; rec.Commands = commands; rec.CommandText = string.Join("; ", commands.Select(Describe)); rec.TraceHash = TraceRunner.Hash(commands);
            var sw = Stopwatch.StartNew();
            foreach (var cmd in commands)
            {
                TraceRunner.Run(Session, cmd, result); var values = new List<int>(); result.AppendTo(values); rec.Results.Add(values.ToArray());
                if (!HistoryRunnerOk(cmd, result.Status)) { rec.Committed = false; rec.Error = cmd.Name + ": " + result.Status; break; }
            }
            rec.Statuses = rec.Results.Select(r => r[0]).ToArray(); rec.TurnMs = sw.Elapsed.TotalMilliseconds;
            return rec;
        }
        public bool CanUndo => runner != null && runner.History.Cursor > 0;
        public bool CanRedo => runner != null && runner.History.CanRedo;

        public string StateHash(out int issues)
        {
            if (InTick) throw new InvalidOperationException("열린 틱에서는 상태 해시를 계산할 수 없음 (Commit/Rollback 먼저)");
            return Data.HashOf(Session, out issues);
        }

        /// <summary>현재 상태를 Save한다. 새 세션이 같은 해시로 열리는지 확인하는 것은 Load 쪽이다.</summary>
        public string Save(string root, bool withHistory, out string stateHash)
        {
            if (InTick) throw new InvalidOperationException("열린 틱에서는 저장할 수 없음");
            string scratch = Path.Combine(Data.Scratch, "export");
            var input = new GameSave.SaveInput { SourceRoot = Data.DataRoot, SaveId = "play-" + SessionId + "-" + (++seq), SourceDatasetId = Dataset.DatasetId, InitialHash = Dataset.InitialHash, Engine = Engine, Shape = Shape, Seed = Data.Seed };
            input.State = Session.ExportState(scratch); stateHash = CanonicalStateHash.Compute(input.State);
            if (withHistory)
            {
                if (runner == null) throw new InvalidOperationException("이력 전략이 없는 세션은 WithHistory 저장 불가");
                input.Mode = "WithHistory"; input.HistoryStrategy = Strategy; input.History = runner.History; input.StateOf = cp => runner.ExportCheckpoint(cp, scratch);
            }
            var dir = GameSave.Save(root, input, Dataset.Canonical.Master);
            var rec = RecordAction("Save", true, input.Mode); rec.CheckpointHash = stateHash; rec.ArtifactPath = dir;
            return dir;
        }

        /// <summary>저장을 새 세션으로 읽는다. 검증이 끝난 뒤에만 호출자가 현재 세션을 교체한다 (실패 시 예외, 현재 세션 유지).</summary>
        public static PlaySession Load(ExperimentData data, DataSetContext ds, PlaySession like, string dir, bool withHistory)
        {
            var load = GameSave.Load(dir, ds.DatasetId, ds.Complexity, ds.Canonical.Master, ds.InitialHash, like.Engine, like.Shape, data.Seed, "FixedV1", withHistory ? like.Strategy : "None");
            var p = new PlaySession(data, ds, like.Engine, like.Shape, withHistory ? like.Strategy : "", like.ActiveIds.Length) { Depth = like.Depth };
            try
            {
                string scratch = Path.Combine(data.Scratch, "export");
                if (withHistory)
                    p.runner = GameSave.RestoreHistory(load, StrategyCatalog.Create(like.Strategy, scratch), st => Reopen(data, ds, like.Engine, like.Shape, st), scratch);
                else p.session = Reopen(data, ds, like.Engine, like.Shape, load.State);
                if (p.StateHash(out int issues) != load.StateHash || issues != 0) throw new SaveException("불러온 세션의 해시/검증기 불일치");
                p.Trace.AddRange(like.Trace); p.seq = like.seq;
                var rec = p.RecordAction("Load", true, load.StateHash); rec.Loaded = load; rec.CheckpointHash = load.StateHash; rec.ArtifactPath = dir;
            }
            catch { p.Dispose(); throw; }
            return p;
        }

        static HotPathSession Reopen(ExperimentData data, DataSetContext ds, string engine, string shape, CanonicalDataSet state)
        {
            if (engine == "Collection") return new CollectionSession(state);
            if (engine == "OptimizedCollection") return new OptimizedCollectionSession(state);
            string dir = Path.Combine(data.Scratch, "play-reopen-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string path = ExperimentData.WriteStore(state, ds.DatasetId, CanonicalStateHash.Compute(state), dir, EngineCatalog.StoreOf(engine, shape));
            return EngineCatalog.Create(engine, shape, state, (f, s) => path);
        }

        // ---------------- 재생 ----------------

        /// <summary>기록된 입력을 같은 초기 상태의 다른 엔진 세션에 그대로 재생하고 명령별 결과·최종 해시를 대조한다.</summary>
        public string Replay(string engine, string shape, out string replayHash)
        {
            replayHash = null;
            string strategy = Trace.Any(t => t.Kind == "Undo" || t.Kind == "Redo") || History != null ?
                (EngineCatalog.IsCanonical(engine) ? "CSharpDeepCopy" : engine == "LiteDB" ? "LiteDbHistory" : "SQLiteSnapshot") : null;
            if (Trace.Any(t => t.Kind == "Begin")) strategy = null;
            var other = Open(Data, Dataset, engine, shape, strategy, ActiveIds.Length, Depth);
            try
            {
                foreach (var rec in Trace)
                {
                    PlayRecord actual = null;
                    switch (rec.Kind)
                    {
                        case "Turn": actual = other.ExecuteTurn(rec.Label, rec.Commands, rec.ForceFailAfter); break;
                        case "AtomicHot": actual = other.AtomicHotRun(rec.AtomicWorkload, rec.AtomicCommand); break;
                        case "Manual": actual = other.ManualCommand(rec.Label, rec.Commands); break;
                        case "Undo": other.Undo(); actual = other.Trace.Last(); break;
                        case "Redo": other.Redo(); actual = other.Trace.Last(); break;
                        case "Begin": case "Commit": case "Rollback": other.ManualBoundary(rec.Kind); actual = other.Trace.Last(); break;
                        case "Save": if (other.StateHash(out _) != rec.CheckpointHash) return $"#{rec.Seq} 저장 해시 불일치"; break;
                        case "Load":
                            other.Dispose();
                            var loaded = rec.Loaded;
                            string targetStrategy = loaded.History == null ? null : EngineCatalog.IsCanonical(engine) ? "CSharpDeepCopy" : engine == "LiteDB" ? "LiteDbHistory" : "SQLiteSnapshot";
                            other = new PlaySession(Data, Dataset, engine, shape, targetStrategy, ActiveIds.Length) { Depth = Depth };
                            string scratch = Path.Combine(Data.Scratch, "export");
                            if (targetStrategy == null) other.session = Reopen(Data, Dataset, engine, shape, loaded.State);
                            else
                            {
                                var manifest = (Newtonsoft.Json.Linq.JObject)loaded.Manifest.DeepClone(); manifest["HistoryStrategy"] = targetStrategy;
                                var copy = new LoadedSave { Manifest = manifest, State = loaded.State, StateHash = loaded.StateHash, History = loaded.History, Cursor = loaded.Cursor, Depth = loaded.Depth, NextCheckpointId = loaded.NextCheckpointId };
                                other.runner = GameSave.RestoreHistory(copy, StrategyCatalog.Create(targetStrategy, scratch), st => Reopen(Data, Dataset, engine, shape, st), scratch);
                            }
                            if (other.StateHash(out _) != rec.CheckpointHash) return $"#{rec.Seq} 불러오기 해시 불일치";
                            break;
                        default: return $"#{rec.Seq} 알 수 없는 이벤트 {rec.Kind}";
                    }
                    if (actual != null && (actual.Committed != rec.Committed || actual.Results.Count != rec.Results.Count || actual.Results.Where((r,i) => !r.SequenceEqual(rec.Results[i])).Any())) return $"#{rec.Seq} 결과 불일치";
                }
                replayHash = other.StateHash(out int issues);
                return issues == 0 ? null : "재생 상태 검증 실패";
            }
            finally { other.Dispose(); }
        }

        /// <summary>정규화된 통합 Trace SHA-256 (버전 태그 포함). 기존 TraceRunner.Hash 형식은 건드리지 않는다.</summary>
        public string TraceSha256() => Hashing.Sha256Text(TraceVersion + "|" + string.Join("|", Trace.Select(t => t.Kind + ":" + t.TraceHash + ":" + t.ForceFailAfter + ":" + t.Committed + ":" + t.CheckpointHash)));

        public string TraceText() { var sb = new StringBuilder(); foreach (var t in Trace) sb.AppendLine($"#{t.Seq} tick={t.Tick} turn={t.Turn} {t.Label} {(t.Committed ? "OK" : "FAIL " + t.Error)} [{t.CommandText}] -> {string.Join(" ", t.Statuses ?? new int[0])} ({t.TurnMs:F3}ms)"); return sb.ToString(); }

        public void Dispose()
        {
            if (Disposed) return; Disposed = true;
            if (runner != null) runner.Dispose(); else session?.Dispose();
        }
    }
}
