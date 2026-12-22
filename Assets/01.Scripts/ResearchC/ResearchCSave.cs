using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchC
{
    public sealed class SaveException : Exception { public SaveException(string message) : base(message) { } }

    /// <summary>
    /// Runtime 전체(11개 모델)를 손실 없이 typed JSON으로 바꾼다. 생성자 매개변수 이름 = 필드 이름 규약을 이용한다.
    /// int/long/bool/문자열은 그대로, Enum은 정수, float/double은 비트(Int32/Int64), UInt64는 10진 문자열이다. 누락·추가·형식 오류는 거부한다.
    /// </summary>
    public static class PortableState
    {
        static readonly string[] ListFields = { "Entities", "Transforms", "Inventory", "Equipment", "Statuses", "Skills", "Quests", "Relations", "PartyMembers", "Attributes" };

        static JObject Encode(object o)
        {
            var t = o.GetType(); var ctor = t.GetConstructors().Single(); var j = new JObject();
            foreach (var p in ctor.GetParameters())
            {
                var f = t.GetField(p.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase) ?? throw new SaveException($"{t.Name}.{p.Name} 필드 없음");
                object v = f.GetValue(o);
                if (v is float sf) j[p.Name] = BitConverter.SingleToInt32Bits(sf);
                else if (v is double d) j[p.Name] = BitConverter.DoubleToInt64Bits(d);
                else if (v is ulong u) j[p.Name] = u.ToString();
                else if (v is Enum) j[p.Name] = Convert.ToInt64(v);
                else if (v == null) j[p.Name] = JValue.CreateNull();
                else j[p.Name] = new JValue(v);
            }
            return j;
        }

        static object Decode(Type t, JToken token)
        {
            if (!(token is JObject j)) throw new SaveException($"{t.Name} 항목이 객체가 아님");
            var ctor = t.GetConstructors().Single(); var ps = ctor.GetParameters();
            if (j.Count != ps.Length) throw new SaveException($"{t.Name} 필드 수 불일치");
            var args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                var p = ps[i]; var v = j[p.Name] ?? throw new SaveException($"{t.Name}.{p.Name} 누락");
                Type pt = p.ParameterType;
                try
                {
                    if (pt == typeof(string)) { if (v.Type != JTokenType.String && v.Type != JTokenType.Null) throw new SaveException("문자열 아님"); args[i] = v.Type == JTokenType.Null ? null : (string)v; }
                    else if (pt == typeof(bool)) { if (v.Type != JTokenType.Boolean) throw new SaveException("bool 아님"); args[i] = (bool)v; }
                    else if (pt == typeof(ulong)) { if (v.Type != JTokenType.String) throw new SaveException("UInt64 문자열 아님"); args[i] = ulong.Parse((string)v, System.Globalization.CultureInfo.InvariantCulture); }
                    else
                    {
                        if (v.Type != JTokenType.Integer) throw new SaveException("정수 아님");
                        long n = (long)v;
                        if (pt == typeof(float)) args[i] = BitConverter.Int32BitsToSingle(checked((int)n));
                        else if (pt == typeof(double)) args[i] = BitConverter.Int64BitsToDouble(n);
                        else if (pt == typeof(long)) args[i] = n;
                        else if (pt == typeof(int)) args[i] = checked((int)n);
                        else if (pt.IsEnum) { var e = Enum.ToObject(pt, checked((int)n)); if (!Enum.IsDefined(pt, e)) throw new SaveException("정의되지 않은 Enum 값"); args[i] = e; }
                        else throw new SaveException("지원하지 않는 형식 " + pt.Name);
                    }
                }
                catch (SaveException ex) { throw new SaveException($"{t.Name}.{p.Name}: {ex.Message}"); }
                catch (Exception ex) when (ex is OverflowException || ex is FormatException) { throw new SaveException($"{t.Name}.{p.Name}: 값 범위/형식 오류"); }
            }
            return ctor.Invoke(args);
        }

        public static JObject Encode(RuntimeData r)
        {
            var j = new JObject { ["World"] = Encode(r.World) };
            foreach (var name in ListFields) j[name] = new JArray(((IEnumerable)typeof(RuntimeData).GetField(name).GetValue(r)).Cast<object>().Select(Encode));
            return j;
        }

        public static RuntimeData Decode(JToken token)
        {
            if (!(token is JObject j) || j.Count != ListFields.Length + 1) throw new SaveException("Runtime 최상위 구조 불일치");
            var r = new RuntimeData((WorldState)Decode(typeof(WorldState), j["World"] ?? throw new SaveException("World 누락")));
            foreach (var name in ListFields)
            {
                var f = typeof(RuntimeData).GetField(name); var list = (IList)f.GetValue(r);
                var arr = j[name] as JArray ?? throw new SaveException($"{name} 배열 누락");
                Type et = f.FieldType.GetGenericArguments()[0];
                foreach (var item in arr) list.Add(Decode(et, item));
            }
            return r;
        }
    }

    public sealed class SaveFile { public string Name; public long Size; public string Sha256; }

    /// <summary>불러온 결과. 활성 세션은 호출자가 검증 뒤에 교체한다 (실패하면 SaveException).</summary>
    public sealed class LoadedSave
    {
        public JObject Manifest; public CanonicalDataSet State; public string StateHash;
        public List<Checkpoint> History; public int Cursor; public int Depth; public long NextCheckpointId;
        public string NativeDbPath;
    }

    /// <summary>C 전용 Save 묶음: manifest.json + state.json(+history.json, +native.db). 원본 V2 발행물과 분리된 격리 경로에만 쓴다.</summary>
    public static class GameSave
    {
        public const int SaveFormatVersion = 1, HistoryFormatVersion = 2;
        static readonly string[] ManifestKeys = { "SaveFormatVersion", "CanonicalSchemaVersion", "CanonicalHashFormatVersion", "HistoryFormatVersion", "SaveId", "SourceDatasetId", "InitialCanonicalHash", "Engine", "Shape", "HistoryStrategy", "SaveMode",
            "Complexity", "Seed", "Distribution", "CurrentCheckpointId", "Cursor", "HistoryDepth", "NextCheckpointId", "Tick", "Turn", "RuntimeCounts", "CanonicalStateHash", "Files" };

        public sealed class SaveInput
        {
            public string SaveId, SourceDatasetId, InitialHash, Engine, Shape, HistoryStrategy = "None", Mode = "StateOnly", Distribution = "FixedV1";
            public string SourceRoot;
            public int Seed = 42;
            public CanonicalDataSet State;
            public CheckpointHistory History;                    // WithHistory
            public Func<Checkpoint, CanonicalDataSet> StateOf;   // WithHistory: 체크포인트별 Runtime 상태 (DeepCopy payload)
            public Action<string> NativeWriter;                  // 선택: 실제 SQLite backup 파일 작성
            public bool InTick;
        }

        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create()) using (var f = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
        }

        static JObject Counts(RuntimeData r) => new JObject { ["World"] = 1, ["Total"] = r.TotalCount, ["Entities"] = r.Entities.Count, ["Transforms"] = r.Transforms.Count, ["Inventory"] = r.Inventory.Count, ["Equipment"] = r.Equipment.Count, ["Statuses"] = r.Statuses.Count,
            ["Skills"] = r.Skills.Count, ["Quests"] = r.Quests.Count, ["Relations"] = r.Relations.Count, ["PartyMembers"] = r.PartyMembers.Count, ["Attributes"] = r.Attributes.Count };

        static void WriteJson(string path, JToken j) => File.WriteAllText(path, j.ToString(Formatting.None), new UTF8Encoding(false));

        // The project's Newtonsoft version predates DuplicatePropertyNameHandling.
        static JToken ParseStrict(string text)
        {
            using (var scan = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
            {
                var keys = new Stack<HashSet<string>>();
                while (scan.Read())
                {
                    if (scan.TokenType == JsonToken.StartObject) keys.Push(new HashSet<string>(StringComparer.Ordinal));
                    else if (scan.TokenType == JsonToken.EndObject) keys.Pop();
                    else if (scan.TokenType == JsonToken.PropertyName && !keys.Peek().Add((string)scan.Value))
                        throw new SaveException("JSON 중복 필드: " + scan.Value);
                    else if (scan.TokenType == JsonToken.Comment) throw new SaveException("JSON 주석은 허용하지 않음");
                }
            }
            using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
                return JToken.ReadFrom(reader);
        }
        static bool IsHash(string value) => value != null && value.Length == 64 && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');

        static JArray EncodeCommands(IEnumerable<TraceCommand> commands)
        {
            var list = new JArray();
            foreach (var c in commands)
            {
                if (c.IsCold)
                {
                    var k = c.Cold;
                    list.Add(new JArray(c.Tick, 1, (int)k.Op, k.Category, k.EntityId, k.A, k.B, k.C,
                        BitConverter.SingleToInt32Bits(k.X), BitConverter.SingleToInt32Bits(k.Y), BitConverter.SingleToInt32Bits(k.Z), k.FailAfter, k.Mode));
                }
                else
                {
                    var k = c.Hot;
                    list.Add(new JArray(c.Tick, 0, (int)k.Op, k.Category, k.EntityId, k.Key, k.Amount,
                        BitConverter.SingleToInt32Bits(k.X), BitConverter.SingleToInt32Bits(k.Y), BitConverter.SingleToInt32Bits(k.X2), BitConverter.SingleToInt32Bits(k.Y2), k.BatchStart));
                }
            }
            return list;
        }

        static TraceCommand[] DecodeCommands(JToken value)
        {
            if (!(value is JArray rows)) throw new SaveException("Trace 배열 없음");
            var result = new List<TraceCommand>();
            foreach (var token in rows)
            {
                if (!(token is JArray row) || row.Count < 2 || row.Any(x => x.Type != JTokenType.Integer))
                    throw new SaveException("Trace 입력 형식 오류");
                int I(int i) => checked((int)(long)row[i]);
                float F(int i) => BitConverter.Int32BitsToSingle(I(i));
                var c = new TraceCommand { Tick = I(0) };
                if (I(1) == 1 && row.Count == 13 && Enum.IsDefined(typeof(ColdOp), I(2)))
                {
                    c.IsCold = true;
                    c.Cold = new ColdCommand { Op = (ColdOp)I(2), Category = I(3), EntityId = I(4), A = I(5), B = I(6), C = I(7),
                        X = F(8), Y = F(9), Z = F(10), FailAfter = I(11), Mode = I(12) };
                }
                else if (I(1) == 0 && row.Count == 12 && Enum.IsDefined(typeof(HotOp), I(2)))
                {
                    var op = (HotOp)I(2);
                    if (op == HotOp.H08 || op == HotOp.H10) throw new SaveException("이력 턴에서 자체 트랜잭션 명령 불가");
                    c.Hot = new HotCommand { Op = op, Category = I(3), EntityId = I(4), Key = I(5), Amount = I(6),
                        X = F(7), Y = F(8), X2 = F(9), Y2 = F(10), BatchStart = I(11) };
                }
                else throw new SaveException("Trace 명령 타입/필드 불일치");
                result.Add(c);
            }
            return result.ToArray();
        }

        static bool Overlaps(string a, string b)
        {
            string Full(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Full(a).StartsWith(Full(b), StringComparison.OrdinalIgnoreCase) ||
                Full(b).StartsWith(Full(a), StringComparison.OrdinalIgnoreCase);
        }

        public static void ValidateOutputRoot(string root, string sourceRoot)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(sourceRoot))
                throw new SaveException("저장 루트와 원본 데이터 루트 필요");
            if (Overlaps(root, sourceRoot) || Overlaps(root, UnityEngine.Application.streamingAssetsPath))
                throw new SaveException("저장 루트가 보호된 원본 발행 경로와 겹침");
        }

        /// <summary>staging에 쓰고 재개방 검증한 뒤 완료 디렉터리로 발행한다. 기존 저장은 덮어쓰지 않는다. 반환: 완료 디렉터리.</summary>
        public static string Save(string root, SaveInput s, MasterData master)
        {
            if (s.InTick) throw new SaveException("열린 트랜잭션에서는 저장할 수 없음");
            ValidateOutputRoot(root, s.SourceRoot);
            if (string.IsNullOrWhiteSpace(s.SaveId) || s.SaveId.Any(c => !(char.IsLetterOrDigit(c) || c == '-' || c == '_'))) throw new SaveException("SaveId 형식 오류");
            if (!IsHash(s.InitialHash)) throw new SaveException("InitialCanonicalHash 형식 오류");
            string finalDir = Path.Combine(root, s.SaveId), staging = Path.Combine(root, s.SaveId + ".staging-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(finalDir) || Directory.Exists(staging)) throw new SaveException("이미 존재하는 저장 묶음은 덮어쓰지 않음");
            Directory.CreateDirectory(staging);
            try
            {
                var files = new List<string> { "state.json" };
                var rt = s.State.Runtime;
                string stateHash = CanonicalStateHash.Compute(s.State);
                WriteJson(Path.Combine(staging, "state.json"), PortableState.Encode(rt));
                long cur = 0; int cursor = 0, depth = 0; long next = 0;
                if (s.Mode == "WithHistory")
                {
                    if (s.History == null || s.StateOf == null) throw new SaveException("WithHistory에는 이력과 상태 조회가 필요");
                    var cps = new JArray();
                    foreach (var cp in s.History.All)
                    {
                        var st = s.StateOf(cp);
                        cps.Add(new JObject { ["Id"] = cp.Id, ["ParentId"] = cp.ParentId, ["Turn"] = cp.Turn, ["Tick"] = cp.Tick, ["CommandCount"] = cp.CommandCount, ["TraceHash"] = cp.TraceHash ?? "", ["Random"] = cp.Random.ToString(),
                            ["StateHash"] = CanonicalStateHash.Compute(st), ["Runtime"] = PortableState.Encode(st.Runtime),
                            ["Commands"] = EncodeCommands(cp.Commands), ["ExpectedStatuses"] = new JArray(cp.ExpectedStatuses) });
                    }
                    WriteJson(Path.Combine(staging, "history.json"), new JObject { ["HistoryFormatVersion"] = HistoryFormatVersion, ["Depth"] = s.History.Depth, ["Cursor"] = s.History.Cursor, ["NextCheckpointId"] = s.History.NextCheckpointId, ["Checkpoints"] = cps });
                    files.Add("history.json"); cur = s.History.Current.Id; cursor = s.History.Cursor; depth = s.History.Depth; next = s.History.NextCheckpointId;
                }
                if (s.NativeWriter != null) { s.NativeWriter(Path.Combine(staging, "native.db")); files.Add("native.db"); }
                var manifest = new JObject
                {
                    ["SaveFormatVersion"] = SaveFormatVersion, ["CanonicalSchemaVersion"] = CanonicalDataSet.SchemaVersion, ["CanonicalHashFormatVersion"] = CanonicalStateHash.FormatVersion, ["HistoryFormatVersion"] = HistoryFormatVersion,
                    ["SaveId"] = s.SaveId, ["SourceDatasetId"] = s.SourceDatasetId, ["InitialCanonicalHash"] = s.InitialHash, ["Engine"] = s.Engine, ["Shape"] = s.Shape, ["HistoryStrategy"] = s.HistoryStrategy, ["SaveMode"] = s.Mode,
                    ["Complexity"] = s.State.Complexity.ToString(), ["Seed"] = s.Seed, ["Distribution"] = s.Distribution, ["CurrentCheckpointId"] = cur, ["Cursor"] = cursor, ["HistoryDepth"] = depth, ["NextCheckpointId"] = next,
                    ["Tick"] = rt.World.CurrentTick, ["Turn"] = rt.World.CurrentTurn, ["RuntimeCounts"] = Counts(rt), ["CanonicalStateHash"] = stateHash,
                    ["Files"] = new JArray(files.Select(f => { var fi = new FileInfo(Path.Combine(staging, f)); return new JObject { ["Name"] = f, ["Size"] = fi.Length, ["Sha256"] = Sha256File(fi.FullName) }; })),
                };
                WriteJson(Path.Combine(staging, "manifest.json"), manifest);
                Load(staging, s.SourceDatasetId, s.State.Complexity, master, s.InitialHash, s.Engine, s.Shape, s.Seed, s.Distribution, s.HistoryStrategy);
                Directory.Move(staging, finalDir);
                return finalDir;
            }
            catch { if (Directory.Exists(staging)) Directory.Delete(staging, true); throw; }
        }

        static long LongOf(JObject j, string key) { var t = j[key]; if (t == null || t.Type != JTokenType.Integer) throw new SaveException($"{key} 누락 또는 정수 아님"); return (long)t; }
        static string StrOf(JObject j, string key) { var t = j[key]; if (t == null || t.Type != JTokenType.String) throw new SaveException($"{key} 누락 또는 문자열 아님"); return (string)t; }

        /// <summary>디렉터리의 저장을 읽고 검증한다. 어떤 검증이든 실패하면 SaveException이며 호출자의 활성 세션은 건드리지 않는다.</summary>
        public static LoadedSave Load(string dir, string expectedSourceDatasetId, DataComplexity expectedComplexity, MasterData master,
            string expectedInitialHash, string expectedEngine, string expectedShape, int expectedSeed = 42, string expectedDistribution = "FixedV1",
            string expectedStrategy = "None")
        {
            string manifestPath = Path.Combine(dir, "manifest.json");
            if (!File.Exists(manifestPath)) throw new SaveException("manifest.json 없음");
            JObject m;
            try { m = ParseStrict(File.ReadAllText(manifestPath)) as JObject ?? throw new SaveException("Manifest는 객체여야 함"); }
            catch (JsonException ex) { throw new SaveException("manifest.json 해석 실패: " + ex.Message); }
            foreach (var k in ManifestKeys) if (m[k] == null) throw new SaveException($"Manifest.{k} 누락");
            if (m.Count != ManifestKeys.Length) throw new SaveException("Manifest에 알 수 없는 키가 있음");
            if (LongOf(m, "SaveFormatVersion") != SaveFormatVersion) throw new SaveException("알 수 없는 SaveFormatVersion");
            if (LongOf(m, "CanonicalSchemaVersion") != CanonicalDataSet.SchemaVersion) throw new SaveException("CanonicalSchemaVersion 불일치");
            if (LongOf(m, "CanonicalHashFormatVersion") != CanonicalStateHash.FormatVersion) throw new SaveException("CanonicalHashFormatVersion 불일치");
            if (LongOf(m, "HistoryFormatVersion") != HistoryFormatVersion) throw new SaveException("알 수 없는 HistoryFormatVersion");
            if (StrOf(m, "SourceDatasetId") != expectedSourceDatasetId) throw new SaveException("다른 데이터셋의 저장 파일 (SourceDatasetId 불일치)");
            if (StrOf(m, "Complexity") != expectedComplexity.ToString()) throw new SaveException("다른 Complexity의 저장 파일");
            if (!IsHash(expectedInitialHash) || StrOf(m, "InitialCanonicalHash") != expectedInitialHash ||
                StrOf(m, "Engine") != expectedEngine || StrOf(m, "Shape") != expectedShape ||
                LongOf(m, "Seed") != expectedSeed || StrOf(m, "Distribution") != expectedDistribution ||
                StrOf(m, "HistoryStrategy") != expectedStrategy)
                throw new SaveException("원본 해시·엔진·Shape·시드·분포·복구 방식 불일치");

            var registered = new HashSet<string>(StringComparer.Ordinal) { "manifest.json" };
            var files = m["Files"] as JArray ?? throw new SaveException("Manifest.Files 형식 오류");
            foreach (JObject f in files)
            {
                string name = StrOf(f, "Name");
                if (f.Count != 3 || (name != "state.json" && name != "history.json" && name != "native.db") || !registered.Add(name))
                    throw new SaveException("등록 파일명·중복·필드 오류");
                string path = Path.Combine(dir, name);
                if (!File.Exists(path)) throw new SaveException($"등록된 파일 없음: {name}");
                if (new FileInfo(path).Length != LongOf(f, "Size")) throw new SaveException($"파일 크기 불일치(손상/절단): {name}");
                if (Sha256File(path) != StrOf(f, "Sha256")) throw new SaveException($"파일 SHA-256 불일치: {name}");
            }
            foreach (var extra in Directory.GetFileSystemEntries(dir).Select(Path.GetFileName)) if (!registered.Contains(extra)) throw new SaveException($"등록되지 않은 파일: {extra}");
            if (!registered.Contains("state.json")) throw new SaveException("필수 파일 state.json 누락");

            var result = new LoadedSave { Manifest = m };
            RuntimeData rt;
            try { rt = PortableState.Decode(ParseStrict(File.ReadAllText(Path.Combine(dir, "state.json")))); }
            catch (JsonException ex) { throw new SaveException("state.json 해석 실패: " + ex.Message); }
            var state = new CanonicalDataSet(expectedComplexity, master, rt);
            var issues = CanonicalStateValidator.Validate(state);
            if (issues.Count != 0) throw new SaveException("Canonical 검증기 위반 " + issues.Count + "건");
            string hash = CanonicalStateHash.Compute(state);
            if (hash != StrOf(m, "CanonicalStateHash")) throw new SaveException("CanonicalStateHash 불일치");
            var c = m["RuntimeCounts"] as JObject ?? throw new SaveException("RuntimeCounts 형식 오류");
            var actualCounts = Counts(rt);
            if (c.Count != actualCounts.Count || actualCounts.Properties().Any(x => LongOf(c, x.Name) != (long)x.Value))
                throw new SaveException("RuntimeCounts 불일치");
            if (rt.World.CurrentTick != LongOf(m, "Tick") || rt.World.CurrentTurn != LongOf(m, "Turn")) throw new SaveException("Tick/Turn 불일치");
            result.State = state; result.StateHash = hash;

            string mode = StrOf(m, "SaveMode");
            if (mode == "WithHistory")
            {
                if (!registered.Contains("history.json")) throw new SaveException("WithHistory인데 history.json 없음");
                JObject h;
                try { h = ParseStrict(File.ReadAllText(Path.Combine(dir, "history.json"))) as JObject ?? throw new SaveException("history.json 객체 오류"); }
                catch (JsonException ex) { throw new SaveException("history.json 해석 실패: " + ex.Message); }
                if (LongOf(h, "HistoryFormatVersion") != HistoryFormatVersion) throw new SaveException("history.json 버전 불일치");
                var cps = new List<Checkpoint>();
                foreach (JObject cp in (JArray)h["Checkpoints"])
                {
                    var st = new CanonicalDataSet(expectedComplexity, master, PortableState.Decode(cp["Runtime"]));
                    if (CanonicalStateValidator.Validate(st).Count != 0) throw new SaveException("이력 체크포인트 상태가 검증기 위반");
                    string sh = CanonicalStateHash.Compute(st);
                    if (sh != StrOf(cp, "StateHash")) throw new SaveException($"체크포인트 {LongOf(cp, "Id")} 해시 불일치");
                    long commands = LongOf(cp, "CommandCount");
                    string trace = StrOf(cp, "TraceHash");
                    if (commands < 0 || commands > int.MaxValue || (commands > 0 && !IsHash(trace)) ||
                        LongOf(cp, "Turn") != st.Runtime.World.CurrentTurn || LongOf(cp, "Tick") != st.Runtime.World.CurrentTick ||
                        !ulong.TryParse(StrOf(cp, "Random"), out ulong random) || random != st.Runtime.World.RandomState)
                        throw new SaveException("체크포인트 명령·World 메타데이터 불일치");
                    var inputs = DecodeCommands(cp["Commands"]);
                    var statuses = cp["ExpectedStatuses"] as JArray ?? throw new SaveException("Trace 결과 상태 배열 누락");
                    if (inputs.Length != commands || statuses.Count != commands || statuses.Any(x => x.Type != JTokenType.Integer) ||
                        (commands > 0 && TraceRunner.Hash(inputs) != trace))
                        throw new SaveException("Trace 명령 수/입력 해시 불일치");
                    cps.Add(new Checkpoint { Id = LongOf(cp, "Id"), ParentId = LongOf(cp, "ParentId"), Turn = st.Runtime.World.CurrentTurn, Tick = st.Runtime.World.CurrentTick, CommandCount = (int)commands,
                        TraceHash = trace, Random = random, StateHash = sh, Payload = st, Commands = inputs,
                        ExpectedStatuses = statuses.Select(x => checked((int)(long)x)).ToArray() });
                }
                result.Depth = (int)LongOf(h, "Depth"); result.Cursor = (int)LongOf(h, "Cursor"); result.NextCheckpointId = LongOf(h, "NextCheckpointId");
                if (result.Depth != LongOf(m, "HistoryDepth") || result.Cursor != LongOf(m, "Cursor") || result.NextCheckpointId != LongOf(m, "NextCheckpointId")) throw new SaveException("이력 Cursor/Depth/NextId가 Manifest와 다름");
                try { CheckpointHistory.Restore(result.Depth, cps, result.Cursor, result.NextCheckpointId); } catch (ArgumentException ex) { throw new SaveException("이력 구조 불일치: " + ex.Message); }
                if (cps[result.Cursor].Id != LongOf(m, "CurrentCheckpointId") || cps[result.Cursor].StateHash != hash) throw new SaveException("Cursor 체크포인트가 현재 상태와 다름");
                result.History = cps;
            }
            else if (mode != "StateOnly" || registered.Contains("history.json") || LongOf(m, "CurrentCheckpointId") != 0 ||
                LongOf(m, "Cursor") != 0 || LongOf(m, "HistoryDepth") != 0 || LongOf(m, "NextCheckpointId") != 0)
                throw new SaveException("StateOnly의 이력 정보 오류");
            if (registered.Contains("native.db"))
            {
                if (expectedStrategy != "SQLiteNativeBackup") throw new SaveException("native.db 저장 방식 불일치");
                result.NativeDbPath = Path.Combine(dir, "native.db");
                IV2FormatBuilder builder = expectedShape switch
                {
                    "Relational" => new SqliteV2FormatBuilder(),
                    "Document" => new SqliteDocumentV2FormatBuilder(),
                    "Sparse" => new SqliteSparseV2FormatBuilder(),
                    _ => throw new SaveException("native.db Shape 오류")
                };
                try
                {
                    var actual = builder.Read(result.NativeDbPath).Data;
                    if (CanonicalStateValidator.Validate(actual).Count != 0 || CanonicalStateHash.Compute(actual) != hash)
                        throw new SaveException("native.db 실제 재개방 해시 불일치");
                }
                catch (Exception e) when (!(e is SaveException)) { throw new SaveException("native.db 재개방 오류: " + e.Message); }
            }
            else if (expectedStrategy == "SQLiteNativeBackup") throw new SaveException("native.db 누락");
            return result;
        }

        /// <summary>Rebuilds the requested history strategy by replaying retained typed
        /// commands from the oldest portable checkpoint, checking every actual state.</summary>
        public static HistoryRunner RestoreHistory(LoadedSave save, HistoryStrategy strategy,
            Func<CanonicalDataSet, HotPathSession> create, string scratch)
        {
            if (save.History == null || save.History.Count == 0 ||
                (string)save.Manifest["HistoryStrategy"] != strategy.Name)
                throw new SaveException("저장 이력 방식 불일치");
            HistoryRunner run = null;
            HotPathSession session = null;
            try
            {
                session = create((CanonicalDataSet)save.History[0].Payload);
                run = new HistoryRunner(strategy, session, save.Depth);
                session = null;
                run.Initialize();
                void Verify(int i)
                {
                    var actual = run.Session.ExportState(scratch);
                    if (CanonicalStateValidator.Validate(actual).Count != 0 ||
                        CanonicalStateHash.Compute(actual) != save.History[i].StateHash)
                        throw new SaveException($"이력 실제 재생 해시 불일치: {save.History[i].Id}");
                }
                Verify(0);
                for (int i = 1; i < save.History.Count; i++)
                {
                    var cp = save.History[i];
                    var outcome = run.RunTurn(cp.Commands, cp.TraceHash, expectedStatuses: cp.ExpectedStatuses);
                    if (!outcome.Committed) throw new SaveException("이력 실제 재생 실패: " + outcome.Error);
                    Verify(i);
                }
                run.History.RestoreIdentifiers(save.History, save.NextCheckpointId);
                if (run.History.Cursor != save.Cursor && run.Restore(save.History[save.Cursor].Id) != MoveResult.Ok)
                    throw new SaveException("저장 커서 복구 실패");
                Verify(save.Cursor);
                return run;
            }
            catch { run?.Dispose(); session?.Dispose(); throw; }
        }
    }
}
