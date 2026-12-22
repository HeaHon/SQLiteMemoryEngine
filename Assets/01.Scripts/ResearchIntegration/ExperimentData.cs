using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchC;
using SQLiteMemoryEngine.ResearchData.Canonical;
using SQLiteMemoryEngine.ResearchData.Storage;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    public sealed class MissingInputException : Exception { public MissingInputException(string message) : base(message) { } }

    public static class EngineCatalog
    {
        public static readonly (V2StorageFormat Format, DataShape Shape)[] Stores =
        {
            (V2StorageFormat.SQLite, DataShape.Relational), (V2StorageFormat.SQLite, DataShape.Document), (V2StorageFormat.SQLite, DataShape.Sparse),
            (V2StorageFormat.LiteDB, DataShape.Relational), (V2StorageFormat.LiteDB, DataShape.Document), (V2StorageFormat.LiteDB, DataShape.Sparse),
        };

        public static bool IsSqlite(string engine) => engine == "SQLiteNative" || engine == "SQLiteORM";
        public static bool IsCanonical(string engine) => engine == "Collection" || engine == "OptimizedCollection";
        public static (V2StorageFormat, DataShape) StoreOf(string engine, string shape) =>
            (engine == "LiteDB" ? V2StorageFormat.LiteDB : V2StorageFormat.SQLite, (DataShape)Enum.Parse(typeof(DataShape), shape));

        /// <summary>B/C 비교군 11개 경로. A는 MasterEngines.EngineNames × 3 Shape(9개)를 쓴다.</summary>
        public static IEnumerable<(string Engine, string Shape)> RuntimePaths()
        {
            yield return ("Collection", "Canonical"); yield return ("OptimizedCollection", "Canonical");
            foreach (var e in new[] { "SQLiteNative", "SQLiteORM", "LiteDB" })
                foreach (var s in new[] { "Relational", "Document", "Sparse" }) yield return (e, s);
        }

        /// <summary>실제 세션을 만든다. SQLite/LiteDB는 DB 파일을 :memory:/MemoryStream으로 적재하고 원본 파일은 읽기만 한다.</summary>
        public static HotPathSession Create(string engine, string shape, CanonicalDataSet canonical, Func<V2StorageFormat, DataShape, string> pathOf)
        {
            if (engine == "Collection") return new CollectionSession(canonical);
            if (engine == "OptimizedCollection") return new OptimizedCollectionSession(canonical);
            var sh = (DataShape)Enum.Parse(typeof(DataShape), shape);
            if (engine == "SQLiteNative") return new SqliteNativeSession(pathOf(V2StorageFormat.SQLite, sh), sh);
            if (engine == "SQLiteORM") return new SqliteOrmSession(pathOf(V2StorageFormat.SQLite, sh), sh);
            if (engine == "LiteDB")
            {
                string p = pathOf(V2StorageFormat.LiteDB, sh);
                return sh == DataShape.Document ? (HotPathSession)new LiteDbDocumentSession(p) : new LiteDbFlatSession(p, sh);
            }
            throw new NotSupportedException(engine + "/" + shape);
        }
    }

    /// <summary>발행된 데이터셋 하나(Scale × Complexity)의 검증된 입력과 읽기 전후 SHA-256.</summary>
    public sealed class DataSetContext
    {
        public DataScale Scale; public DataComplexity Complexity; public string DatasetId, InitialHash, Label;
        public readonly Dictionary<(V2StorageFormat, DataShape), V2Artifact> Artifacts = new Dictionary<(V2StorageFormat, DataShape), V2Artifact>();
        public readonly Dictionary<string, string> ShaBefore = new Dictionary<string, string>();
        public CanonicalDataSet Canonical;
        public double VerifyMs;

        // C 전용 fixture (높은 Tick/Turn/RandomState + C3 다중 보상). 파일은 모두 scratch에만 쓴다.
        public CanonicalDataSet Fixture; public string FixtureHash; public ColdFixtureKeys FixtureKeys;
        public readonly Dictionary<(V2StorageFormat, DataShape), string> FixturePaths = new Dictionary<(V2StorageFormat, DataShape), string>();

        public string PathOf(V2StorageFormat f, DataShape s) => Artifacts[(f, s)].DbPath;
        public string FixturePathOf(V2StorageFormat f, DataShape s) => FixturePaths[(f, s)];

        public IEnumerable<string> InputFiles => Artifacts.Values.SelectMany(a => new[] { a.DbPath, a.ManifestPath });
        public IEnumerable<string> ChangedInputs() => ShaBefore.Where(kv => !File.Exists(kv.Key) || Hashing.Sha256File(kv.Key) != kv.Value).Select(kv => kv.Key);
    }

    /// <summary>DataRoot(읽기 전용)에서 발행물을 열고 검증한다. 없으면 Missing — 자동 생성하지 않는다.</summary>
    public sealed class ExperimentData
    {
        public readonly string DataRoot, Scratch; public readonly int Seed;
        readonly Dictionary<string, DataSetContext> cache = new Dictionary<string, DataSetContext>();

        public ExperimentData(string dataRoot, string scratch, int seed = 42) { DataRoot = dataRoot; Scratch = scratch; Seed = seed; Directory.CreateDirectory(scratch); }

        public static string DatasetIdOf(DataScale scale, DataComplexity cx, int seed, DistributionProfile dist)
            => CanonicalDataGenerator.ComputeDatasetId(new CanonicalDataSpec { RuntimeScale = scale, Complexity = cx, MasterProfile = MasterProfile.RuntimeDefaultV1, DataSeed = seed, Distribution = dist });

        public string ArtifactDir(DataScale scale, DataComplexity cx, DistributionProfile dist, V2StorageFormat f, DataShape s)
            => V2DatasetPath.ArtifactDirectory(DataRoot, f, s, scale.ToString(), DatasetIdOf(scale, cx, Seed, dist));

        /// <summary>필요한 Store만 VerifyPublished로 열고 복원 해시가 일치하는지 확인한다.</summary>
        public DataSetContext Open(DataScale scale, DataComplexity cx, DistributionProfile dist, IEnumerable<(V2StorageFormat, DataShape)> stores)
        {
            string id = DatasetIdOf(scale, cx, Seed, dist);
            string key = scale + "/" + cx + "/" + dist;
            if (!cache.TryGetValue(key, out var ctx))
            {
                ctx = new DataSetContext { Scale = scale, Complexity = cx, DatasetId = id, Label = $"{scale}/{cx}/{dist}" };
                cache[key] = ctx;
            }
            var needed = new HashSet<(V2StorageFormat, DataShape)>(stores) { (V2StorageFormat.SQLite, DataShape.Relational) };
            foreach (var st in EngineCatalog.Stores.Where(needed.Contains))
            {
                if (ctx.Artifacts.ContainsKey(st)) continue;
                string dir = V2DatasetPath.ArtifactDirectory(DataRoot, st.Item1, st.Item2, scale.ToString(), id);
                if (!Directory.Exists(dir)) throw new MissingInputException($"발행물 없음: {dir}");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var a = V2DatasetBuilder.VerifyPublished(dir, st.Item1, st.Item2);
                ctx.VerifyMs += sw.Elapsed.TotalMilliseconds;
                foreach (var f in new[] { a.DbPath, a.ManifestPath }) ctx.ShaBefore[f] = Hashing.Sha256File(f);
                if (ctx.InitialHash == null) { ctx.InitialHash = a.RestoredHash; ctx.Canonical = a.Restored; }
                else if (a.RestoredHash != ctx.InitialHash) throw new InvalidOperationException($"{ctx.Label} {st.Item1}/{st.Item2}: 복원 해시가 다른 저장 조합과 다름");
                ctx.Artifacts[st] = a;
            }
            return ctx;
        }

        /// <summary>C fixture를 준비한다: 높은 World + (C3) 다중 보상 Master. 선택 Store만 scratch에 쓴다.</summary>
        public void PrepareFixture(DataSetContext ctx, IEnumerable<(V2StorageFormat, DataShape)> stores)
        {
            if (ctx.Fixture == null)
            {
                var rt = CFixture.WithHighWorld(ctx.Canonical.Runtime);
                var master = ctx.Complexity == DataComplexity.C3_High ? CFixture.MultiRewardMaster(ctx.Canonical, rt, out _) : null;
                ctx.Fixture = new CanonicalDataSet(ctx.Complexity, master ?? ctx.Canonical.Master, rt);
                if (CanonicalStateValidator.Validate(ctx.Fixture).Count != 0) throw new InvalidOperationException(ctx.Label + ": fixture Canonical 불변 조건 위반");
                ctx.FixtureHash = CanonicalStateHash.Compute(ctx.Fixture);
                ctx.FixtureKeys = ColdFixtureKeys.Pick(ctx.Fixture);
            }
            string dir = Path.Combine(Scratch, "fixture-" + ctx.Scale + "-" + ctx.Complexity);
            Directory.CreateDirectory(dir);
            foreach (var st in stores.Distinct())
            {
                if (ctx.FixturePaths.ContainsKey(st)) continue;
                ctx.FixturePaths[st] = WriteStore(ctx.Fixture, ctx.DatasetId, ctx.FixtureHash, dir, st);
            }
        }

        public static string WriteStore(CanonicalDataSet state, string datasetId, string hash, string dir, (V2StorageFormat, DataShape) st)
        {
            Directory.CreateDirectory(dir);
            IV2FormatBuilder builder;
            switch (st)
            {
                case var s when s == (V2StorageFormat.SQLite, DataShape.Relational): builder = new SqliteV2FormatBuilder(); break;
                case var s when s == (V2StorageFormat.SQLite, DataShape.Document): builder = new SqliteDocumentV2FormatBuilder(); break;
                case var s when s == (V2StorageFormat.SQLite, DataShape.Sparse): builder = new SqliteSparseV2FormatBuilder(); break;
                case var s when s == (V2StorageFormat.LiteDB, DataShape.Relational): builder = new LiteDbRelationalV2FormatBuilder(); break;
                case var s when s == (V2StorageFormat.LiteDB, DataShape.Document): builder = new LiteDbV2FormatBuilder(); break;
                default: builder = new LiteDbSparseV2FormatBuilder(); break;
            }
            string path = Path.Combine(dir, $"{st.Item1}_{st.Item2}.db");
            if (File.Exists(path)) File.Delete(path);
            var header = new V2ArtifactHeader
            {
                DatasetId = datasetId, CanonicalStateHash = hash, SchemaVersion = CanonicalDataSet.SchemaVersion, GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
                HashFormatVersion = CanonicalStateHash.FormatVersion, StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion, Complexity = state.Complexity.ToString(),
                Shape = st.Item2.ToString(), Format = V2DatasetPath.FormatName(st.Item1)
            };
            builder.Write(state, header, path, System.Threading.CancellationToken.None, null);
            if (CanonicalStateHash.Compute(builder.Read(path).Data) != hash) throw new InvalidOperationException("fixture 재개방 해시 불일치: " + path);
            return path;
        }

        public string HashOf(HotPathSession s, out int issues)
        {
            var d = s.ExportState(Path.Combine(Scratch, "export"));
            issues = CanonicalStateValidator.Validate(d).Count;
            return CanonicalStateHash.Compute(d);
        }
    }
}
