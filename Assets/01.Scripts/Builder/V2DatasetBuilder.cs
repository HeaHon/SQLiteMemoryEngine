using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchData.Canonical;

namespace SQLiteMemoryEngine.ResearchData.Storage
{
    /// <summary>V2 물리 저장 포맷. SQLite 파일 하나를 Native와 ORM이 공유한다.</summary>
    public enum V2StorageFormat { SQLite = 1, LiteDB = 2 }

    /// <summary>빌드·검증 실패 단계.</summary>
    public enum V2BuildStage
    {
        Unsupported, Input, Path, Conflict, Write, ReadBack, Header, Validation, Counts, Hash, Files, Manifest, Size, Publish, Cancelled,
    }

    public sealed class V2ArtifactException : Exception
    {
        public V2BuildStage Stage { get; }
        public V2StorageFormat Format { get; }
        public DataShape Shape { get; }

        public V2ArtifactException(V2BuildStage stage, V2StorageFormat format, DataShape shape, string message, Exception inner = null)
            : base($"[{format} × {shape}] {stage}: {message}", inner)
        {
            Stage = stage; Format = format; Shape = shape;
        }
    }

    /// <summary>DB 내부 v2_artifact_meta 한 행/문서.</summary>
    public sealed class V2ArtifactHeader
    {
        public string DatasetId;
        public string CanonicalStateHash;
        public int SchemaVersion;
        public int GeneratorVersion;
        public int HashFormatVersion;
        public int StorageSchemaVersion;
        public string Complexity;
        public string Shape;
        public string Format;

        public static V2ArtifactHeader Expected(DatasetManifest m, V2StorageFormat format, DataShape shape) => new V2ArtifactHeader
        {
            DatasetId = m.DatasetId,
            CanonicalStateHash = m.CanonicalStateHash,
            SchemaVersion = CanonicalDataSet.SchemaVersion,
            GeneratorVersion = CanonicalDataGenerator.GeneratorVersion,
            HashFormatVersion = Canonical.CanonicalStateHash.FormatVersion,
            StorageSchemaVersion = V2DatasetBuilder.StorageSchemaVersion,
            Complexity = m.Complexity,
            Shape = shape.ToString(),
            Format = V2DatasetPath.FormatName(format),
        };

        /// <summary>다른 필드 이름 목록 (같으면 빈 목록).</summary>
        public List<string> Differences(V2ArtifactHeader other)
        {
            var diff = new List<string>();
            foreach (var f in typeof(V2ArtifactHeader).GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (!Equals(f.GetValue(this), f.GetValue(other))) diff.Add($"{f.Name}: 기대 '{f.GetValue(this)}', 실제 '{f.GetValue(other)}'");
            return diff;
        }
    }

    /// <summary>저장소에서 실제로 읽은 결과.</summary>
    public sealed class V2ReadBack
    {
        public V2ArtifactHeader Header;
        public CanonicalDataSet Data;
        public Dictionary<string, long> PhysicalCounts;
    }

    /// <summary>포맷 × Shape별 물리 저장소. Write는 새 파일만 만들고, Read는 새 읽기 전용 연결로 실제 내용을 역변환한다.</summary>
    public interface IV2FormatBuilder
    {
        V2StorageFormat Format { get; }
        DataShape Shape { get; }

        /// <summary>onBatch는 삽입 배치 사이마다 호출된다 (취소 확인 지점).</summary>
        void Write(CanonicalDataSet data, V2ArtifactHeader header, string dbPath, CancellationToken ct, Action onBatch);

        V2ReadBack Read(string dbPath);

        /// <summary>논리 건수로부터 기대 물리 건수 (헤더 1 포함).</summary>
        Dictionary<string, long> ExpectedPhysicalCounts(LogicalRecordCounts counts);
    }

    public sealed class V2Artifact
    {
        public string Directory;
        public string DbPath;
        public string ManifestPath;
        public DatasetManifest Manifest;
        public string RestoredHash;
        public CanonicalDataSet Restored;
    }

    /// <summary>
    /// V2 아티팩트 경로: &lt;root&gt;/V2/&lt;Format&gt;/&lt;Shape&gt;/&lt;RuntimeScale&gt;/&lt;DatasetId&gt;/GameData_V2_&lt;Scale&gt;_&lt;Complexity&gt;_&lt;Shape&gt;.{db,manifest.json}
    /// </summary>
    public static class V2DatasetPath
    {
        public const string RootFolderName = "V2";
        public const string DbExtension = ".db";
        public const string ManifestExtension = ".manifest.json";
        public const string StagingPrefix = ".staging-";
        public const int MaxPathLength = 260;

        static readonly Regex DatasetIdPattern = new Regex("^v2-[0-9a-f]{64}$", RegexOptions.CultureInvariant);

        public static string FormatName(V2StorageFormat format) => format.ToString();

        public static bool IsValidDatasetId(string id) => id != null && DatasetIdPattern.IsMatch(id);

        public static string FileBaseName(string runtimeScale, string complexity, DataShape shape) =>
            $"GameData_V2_{runtimeScale}_{complexity}_{shape}";

        public static string V2Root(string outputRoot)
        {
            if (string.IsNullOrWhiteSpace(outputRoot)) throw new ArgumentException("출력 루트가 비어 있음", nameof(outputRoot));
            return Path.GetFullPath(Path.Combine(outputRoot, RootFolderName));
        }

        /// <summary>지원 목록의 이름과 검증된 DatasetId로만 경로를 만들고, 결과가 V2 루트 안인지 확인한다.</summary>
        public static string ArtifactDirectory(string outputRoot, V2StorageFormat format, DataShape shape, string runtimeScale, string datasetId)
        {
            if (!Enum.IsDefined(typeof(V2StorageFormat), format)) throw new ArgumentException($"미정의 포맷 {(int)format}");
            if (!Enum.IsDefined(typeof(DataShape), shape)) throw new ArgumentException($"미정의 Shape {(int)shape}");
            if (!Enum.GetNames(typeof(DataScale)).Contains(runtimeScale)) throw new ArgumentException($"잘못된 RuntimeScale '{runtimeScale}'");
            if (!IsValidDatasetId(datasetId)) throw new ArgumentException($"잘못된 DatasetId '{datasetId}'");

            string root = V2Root(outputRoot);
            string dir = Path.GetFullPath(Path.Combine(root, FormatName(format), shape.ToString(), runtimeScale, datasetId));
            EnsureInside(root, dir);
            return dir;
        }

        public static void EnsureInside(string root, string path)
        {
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!Path.GetFullPath(path).StartsWith(r, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"경로가 V2 루트 밖: {path}");
        }
    }

    /// <summary>
    /// V2 아티팩트 빌드 진입점. Canonical 결과 한 벌을 지정 포맷 × Shape로 저장하고,
    /// 새 읽기 전용 연결로 역변환·검증한 뒤 DB와 Manifest를 한 디렉터리로 묶어 발행한다.
    /// </summary>
    public static class V2DatasetBuilder
    {
        public const int StorageSchemaVersion = 1;

        public static bool IsSupported(V2StorageFormat format, DataShape shape) => CreateBuilder(format, shape) != null;

        static IV2FormatBuilder CreateBuilder(V2StorageFormat format, DataShape shape)
        {
            if (format == V2StorageFormat.SQLite && shape == DataShape.Relational) return new SqliteV2FormatBuilder();
            if (format == V2StorageFormat.SQLite && shape == DataShape.Document) return new SqliteDocumentV2FormatBuilder();
            if (format == V2StorageFormat.LiteDB && shape == DataShape.Document) return new LiteDbV2FormatBuilder();
            if (format == V2StorageFormat.LiteDB && shape == DataShape.Relational) return new LiteDbRelationalV2FormatBuilder();
            if (format == V2StorageFormat.SQLite && shape == DataShape.Sparse) return new SqliteSparseV2FormatBuilder();
            if (format == V2StorageFormat.LiteDB && shape == DataShape.Sparse) return new LiteDbSparseV2FormatBuilder();
            return null;
        }

        static IV2FormatBuilder RequireBuilder(V2StorageFormat format, DataShape shape) =>
            CreateBuilder(format, shape) ?? throw new V2ArtifactException(V2BuildStage.Unsupported, format, shape, "지원하지 않는 포맷 × Shape 조합 (Unsupported)");

        // ---------------- 빌드 ----------------

        /// <param name="outputRoot">StreamingAssets 또는 테스트 임시 루트. 아래에 V2/ 하위 구조를 만든다.</param>
        /// <param name="onStage">단계 진입과 삽입 배치마다 호출된다 (진행 관찰·취소 지점).</param>
        public static V2Artifact Build(CanonicalGenerationResult result, CanonicalDataSpec spec, V2StorageFormat format, DataShape shape,
            string outputRoot, CancellationToken ct = default, Action<V2BuildStage> onStage = null)
        {
            var builder = RequireBuilder(format, shape);
            var stage = V2BuildStage.Input;
            V2ArtifactException Fail(string msg, Exception inner = null) => new V2ArtifactException(stage, format, shape, msg, inner);
            void Enter(V2BuildStage s) { stage = s; onStage?.Invoke(s); }

            // 1) 원본 사전 검증 (파일 생성 전)
            Enter(V2BuildStage.Input);
            if (result?.DataSet == null || result.Manifest == null) throw Fail("CanonicalGenerationResult가 비어 있음");
            if (spec == null) throw Fail("CanonicalDataSpec이 없음");
            var logical = result.Manifest;
            if (logical.Shape != null || logical.Format != null || logical.PhysicalRecordCounts != null || logical.DataSourceSize != null || logical.StorageSchemaVersion != null)
                throw Fail("입력 Manifest가 논리 Manifest가 아님 (물리 필드가 채워져 있음)");
            if (logical.SchemaVersion != CanonicalDataSet.SchemaVersion || logical.GeneratorVersion != CanonicalDataGenerator.GeneratorVersion ||
                logical.CanonicalHashFormatVersion != CanonicalStateHash.FormatVersion)
                throw Fail($"버전 불일치: Schema {logical.SchemaVersion}, Generator {logical.GeneratorVersion}, HashFormat {logical.CanonicalHashFormatVersion}");
            if (!V2DatasetPath.IsValidDatasetId(logical.DatasetId)) throw Fail($"잘못된 DatasetId '{logical.DatasetId}'");

            DatasetManifest recomputed;
            try { recomputed = CanonicalDataGenerator.CreateResult(result.DataSet, spec).Manifest; }
            catch (Exception ex) { throw Fail("원본 상태 또는 요청 검증 실패: " + ex.Message, ex); }
            if (recomputed.DatasetId != logical.DatasetId) throw Fail($"요청 DatasetId 불일치: Manifest {logical.DatasetId}, 요청 {recomputed.DatasetId}");
            if (recomputed.CanonicalStateHash != logical.CanonicalStateHash) throw Fail($"원본 해시 불일치: Manifest {logical.CanonicalStateHash}, 실제 {recomputed.CanonicalStateHash}");
            var countDiff = CountDifferences(logical.LogicalRecordCounts, recomputed.LogicalRecordCounts);
            if (countDiff.Count > 0) throw Fail("논리 건수 불일치: " + string.Join("; ", countDiff));
            if ((recomputed.DataSeed, recomputed.RuntimeScale, recomputed.RuntimeEntityCount, recomputed.Complexity,
                    recomputed.MasterScale, recomputed.DistributionProfile) !=
                (logical.DataSeed, logical.RuntimeScale, logical.RuntimeEntityCount, logical.Complexity,
                    logical.MasterScale, logical.DistributionProfile))
                throw Fail("Manifest 생성 요청 필드 불일치");
            if (!SameDistribution(recomputed.DistributionSummary, logical.DistributionSummary))
                throw Fail("Manifest 분포 집계 불일치");
            logical = recomputed;

            // 2) 경로와 충돌
            Enter(V2BuildStage.Path);
            string root, dir;
            try
            {
                root = V2DatasetPath.V2Root(outputRoot);
                dir = V2DatasetPath.ArtifactDirectory(outputRoot, format, shape, logical.RuntimeScale, logical.DatasetId);
            }
            catch (ArgumentException ex) { throw Fail(ex.Message, ex); }
            if (Directory.Exists(dir) || File.Exists(dir))
            {
                stage = V2BuildStage.Conflict;
                throw Fail($"최종 경로가 이미 존재함: {dir}");
            }

            string parent = Path.GetDirectoryName(dir);
            string staging = Path.Combine(parent, V2DatasetPath.StagingPrefix + Guid.NewGuid().ToString("N"));
            string baseName = V2DatasetPath.FileBaseName(logical.RuntimeScale, logical.Complexity, shape);
            string dbName = baseName + V2DatasetPath.DbExtension, manifestName = baseName + V2DatasetPath.ManifestExtension;
            // Unity Mono는 Windows MAX_PATH(260)를 넘는 경로를 열지 못한다. 쓰기 전에 거부한다 (journal 부가 파일 이름 포함).
            int longest = Path.Combine(dir, manifestName).Length + 16;
            if (longest >= V2DatasetPath.MaxPathLength)
            {
                stage = V2BuildStage.Path;
                throw Fail($"최종 파일 경로가 너무 김 ({longest} ≥ {V2DatasetPath.MaxPathLength}): 출력 루트를 더 짧은 경로로 지정해야 함");
            }

            try
            {
                Directory.CreateDirectory(parent);
                Directory.CreateDirectory(staging);
                string dbPath = Path.Combine(staging, dbName);

                // 3) 쓰기 (트랜잭션)
                Enter(V2BuildStage.Write);
                var header = V2ArtifactHeader.Expected(logical, format, shape);
                builder.Write(result.DataSet, header, dbPath, ct, () =>
                {
                    ct.ThrowIfCancellationRequested();
                    onStage?.Invoke(V2BuildStage.Write);
                });

                // 4) 새 읽기 전용 연결로 실제 내용 역변환·검증
                Enter(V2BuildStage.ReadBack);
                ct.ThrowIfCancellationRequested();
                var verified = VerifyDb(builder, dbPath, logical, format, shape, ref stage);
                stage = V2BuildStage.Files;
                CheckFiles(staging, new[] { dbName }, format, shape);

                // 5) 아티팩트 Manifest (원본 논리 Manifest 복제 + 물리 정보)
                Enter(V2BuildStage.Manifest);
                ct.ThrowIfCancellationRequested();
                var artifact = logical;
                artifact.Shape = shape.ToString();
                artifact.Format = V2DatasetPath.FormatName(format);
                artifact.StorageSchemaVersion = StorageSchemaVersion;
                artifact.PhysicalRecordCounts = verified.PhysicalCounts;
                artifact.DataSourceSize = new FileInfo(dbPath).Length;
                File.WriteAllText(Path.Combine(staging, manifestName), artifact.ToJson(), new UTF8Encoding(false));

                // 6) 묶음 발행: staging → 최종 이름 한 번 이동
                Enter(V2BuildStage.Publish);
                try { MoveToPublished(staging, dir, ct); }
                catch (IOException ex)
                {
                    stage = Directory.Exists(dir) || File.Exists(dir) ? V2BuildStage.Conflict : V2BuildStage.Publish;
                    throw Fail($"최종 이동 실패: {ex.Message}", ex);
                }
            }
            catch (OperationCanceledException ex)
            {
                CleanupStaging(root, staging);
                throw new V2ArtifactException(V2BuildStage.Cancelled, format, shape, $"{stage} 단계에서 취소됨", ex);
            }
            catch (V2ArtifactException)
            {
                CleanupStaging(root, staging);
                throw;
            }
            catch (Exception ex)
            {
                CleanupStaging(root, staging);
                throw Fail(ex.Message, ex);
            }

            // 7) 발행물 재개방 검증. 실패하면 이번 실행이 만든 최종 디렉터리를 제거한다.
            try { return VerifyPublished(dir, format, shape); }
            catch
            {
                V2DatasetPath.EnsureInside(root, dir);
                Directory.Delete(dir, true);
                throw;
            }
        }

        static void MoveToPublished(string staging, string destination, CancellationToken ct)
        {
            const int maxAttempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Directory.Move(staging, destination);
                    return;
                }
                catch (IOException) when (attempt < maxAttempts && Directory.Exists(staging) &&
                    !Directory.Exists(destination) && !File.Exists(destination))
                {
                    // Windows에서 검사기가 방금 닫은 DB를 잠시 잡고 있으면 디렉터리 이동이 실패할 수 있다.
                    Thread.Sleep(80);
                }
            }
        }

        static void CleanupStaging(string root, string staging)
        {
            if (root == null || staging == null || !Directory.Exists(staging)) return;
            if (!Path.GetFileName(staging).StartsWith(V2DatasetPath.StagingPrefix, StringComparison.Ordinal)) return;
            V2DatasetPath.EnsureInside(root, staging);
            Directory.Delete(staging, true);
        }

        // ---------------- 발행물 검증 ----------------

        /// <summary>발행된 디렉터리의 JSON Manifest와 DB를 다시 열어 헤더·검증기·건수·해시·크기를 대조한다.</summary>
        public static V2Artifact VerifyPublished(string artifactDirectory, V2StorageFormat format, DataShape shape)
        {
            var builder = RequireBuilder(format, shape);
            var stage = V2BuildStage.Files;
            V2ArtifactException Fail(string msg, Exception inner = null) => new V2ArtifactException(stage, format, shape, msg, inner);

            if (string.IsNullOrWhiteSpace(artifactDirectory) || !Directory.Exists(artifactDirectory)) throw Fail($"아티팩트 디렉터리 없음: {artifactDirectory}");
            string dir = Path.GetFullPath(artifactDirectory);
            var manifests = Directory.GetFiles(dir, "*" + V2DatasetPath.ManifestExtension);
            if (manifests.Length != 1) throw Fail($"Manifest 파일 {manifests.Length}개 (1개여야 함)");

            stage = V2BuildStage.Manifest;
            DatasetManifest m;
            try { m = DatasetManifest.FromJson(File.ReadAllText(manifests[0], Encoding.UTF8)); }
            catch (Exception ex) { throw Fail("Manifest JSON 해석 실패: " + ex.Message, ex); }
            if (m == null) throw Fail("Manifest가 비어 있음");
            if (m.Format != V2DatasetPath.FormatName(format) || m.Shape != shape.ToString())
                throw Fail($"포맷/Shape 불일치: Manifest {m.Format} × {m.Shape}, 기대 {format} × {shape}");
            if (m.StorageSchemaVersion != StorageSchemaVersion || m.SchemaVersion != CanonicalDataSet.SchemaVersion ||
                m.GeneratorVersion != CanonicalDataGenerator.GeneratorVersion || m.CanonicalHashFormatVersion != CanonicalStateHash.FormatVersion)
                throw Fail($"버전 불일치: Storage {m.StorageSchemaVersion}, Schema {m.SchemaVersion}, Generator {m.GeneratorVersion}, HashFormat {m.CanonicalHashFormatVersion}");
            if (!V2DatasetPath.IsValidDatasetId(m.DatasetId) || Path.GetFileName(dir) != m.DatasetId)
                throw Fail($"디렉터리 이름과 DatasetId 불일치: {Path.GetFileName(dir)} / {m.DatasetId}");
            CanonicalDataSpec spec;
            try { spec = ReadManifestRequest(m); }
            catch (FormatException ex) { throw Fail(ex.Message, ex); }
            if (m.RuntimeEntityCount != spec.RuntimeEntityCount || m.DatasetId != CanonicalDataGenerator.ComputeDatasetId(spec))
                throw Fail("Manifest의 생성 요청 필드가 RuntimeEntityCount 또는 DatasetId와 일치하지 않음");

            var scaleDir = Path.GetDirectoryName(dir);
            var shapeDir = Path.GetDirectoryName(scaleDir);
            var formatDir = Path.GetDirectoryName(shapeDir);
            if (Path.GetFileName(scaleDir) != m.RuntimeScale || Path.GetFileName(shapeDir) != m.Shape ||
                Path.GetFileName(formatDir) != m.Format || Path.GetFileName(Path.GetDirectoryName(formatDir)) != V2DatasetPath.RootFolderName)
                throw Fail("경로 구조가 V2/<Format>/<Shape>/<Scale>/<DatasetId>와 다름");
            if (m.LogicalRecordCounts == null || m.PhysicalRecordCounts == null || m.DataSourceSize == null)
                throw Fail("물리 아티팩트 필드 누락");

            string baseName = V2DatasetPath.FileBaseName(m.RuntimeScale, m.Complexity, shape);
            string dbName = baseName + V2DatasetPath.DbExtension, manifestName = baseName + V2DatasetPath.ManifestExtension;
            stage = V2BuildStage.Files;
            if (Path.GetFileName(manifests[0]) != manifestName) throw Fail($"Manifest 파일 이름 불일치: {Path.GetFileName(manifests[0])}");
            CheckFiles(dir, new[] { dbName, manifestName }, format, shape, allowUnityMetadata: true);
            string dbPath = Path.Combine(dir, dbName);

            stage = V2BuildStage.ReadBack;
            var verified = VerifyDb(builder, dbPath, m, format, shape, ref stage);

            stage = V2BuildStage.Manifest;
            var data = verified.ReadBack.Data;
            if (data.Runtime.Entities.Count != spec.RuntimeEntityCount ||
                data.Runtime.World.RandomState != SplitMix64.StreamState(CanonicalDataGenerator.StreamWorldRandom, spec.DataSeed))
                throw Fail("복원 상태의 Entity 수 또는 초기 난수 상태가 Manifest 생성 요청과 일치하지 않음");
            DistributionSummary distribution;
            try { distribution = CanonicalDataGenerator.SummarizeDistribution(data, spec.Distribution); }
            catch (InvalidOperationException ex) { throw Fail(ex.Message, ex); }
            if (!SameDistribution(distribution, m.DistributionSummary))
                throw Fail("Manifest 분포 집계가 복원 상태와 일치하지 않음");

            stage = V2BuildStage.Counts;
            var physDiff = DictionaryDifferences(m.PhysicalRecordCounts, verified.PhysicalCounts);
            if (physDiff.Count > 0) throw Fail("Manifest 물리 건수 불일치: " + string.Join("; ", physDiff));

            stage = V2BuildStage.Size;
            long size = new FileInfo(dbPath).Length;
            if (size != m.DataSourceSize) throw Fail($"DB 크기 불일치: Manifest {m.DataSourceSize}, 실제 {size}");

            stage = V2BuildStage.Files;
            CheckFiles(dir, new[] { dbName, manifestName }, format, shape, allowUnityMetadata: true);

            return new V2Artifact
            {
                Directory = dir,
                DbPath = dbPath,
                ManifestPath = Path.Combine(dir, manifestName),
                Manifest = m,
                RestoredHash = verified.Hash,
                Restored = verified.ReadBack.Data,
            };
        }

        static CanonicalDataSpec ReadManifestRequest(DatasetManifest manifest) => new CanonicalDataSpec
        {
            RuntimeScale = ReadEnum<DataScale>(manifest.RuntimeScale, nameof(manifest.RuntimeScale)),
            Complexity = ReadEnum<DataComplexity>(manifest.Complexity, nameof(manifest.Complexity)),
            MasterProfile = ReadEnum<MasterProfile>(manifest.MasterScale, nameof(manifest.MasterScale)),
            DataSeed = manifest.DataSeed,
            Distribution = ReadEnum<DistributionProfile>(manifest.DistributionProfile, nameof(manifest.DistributionProfile)),
        };

        static T ReadEnum<T>(string name, string field) where T : struct, Enum
        {
            if (!Enum.TryParse<T>(name, out var value) || !Enum.IsDefined(typeof(T), value) || value.ToString() != name)
                throw new FormatException($"Manifest {field} 값이 올바르지 않음: '{name}'");
            return value;
        }

        static bool SameDistribution(DistributionSummary expected, DistributionSummary actual) =>
            expected != null && actual != null && JToken.DeepEquals(JToken.FromObject(expected), JToken.FromObject(actual));

        sealed class Verified
        {
            public V2ReadBack ReadBack;
            public string Hash;
            public Dictionary<string, long> PhysicalCounts;
        }

        /// <summary>읽기 전용 역변환 → 헤더 → 검증기 → 논리 건수 → 물리 건수 → 해시 순으로 대조한다.</summary>
        static Verified VerifyDb(IV2FormatBuilder builder, string dbPath, DatasetManifest expected, V2StorageFormat format, DataShape shape, ref V2BuildStage stage)
        {
            var s = stage;
            V2ArtifactException Fail(V2BuildStage st, string msg, Exception inner = null) => new V2ArtifactException(st, format, shape, msg, inner);

            stage = V2BuildStage.ReadBack;
            if (!File.Exists(dbPath)) throw Fail(stage, $"DB 파일 없음: {Path.GetFileName(dbPath)}");
            V2ReadBack rb;
            try { rb = builder.Read(dbPath); }
            catch (Exception ex) { throw Fail(stage, "역변환 실패: " + ex.Message, ex); }

            stage = V2BuildStage.Header;
            var headerDiff = V2ArtifactHeader.Expected(expected, format, shape).Differences(rb.Header);
            if (headerDiff.Count > 0) throw Fail(stage, "DB 헤더 불일치: " + string.Join("; ", headerDiff));

            stage = V2BuildStage.Validation;
            var issues = CanonicalStateValidator.Validate(rb.Data);
            if (issues.Count > 0) throw Fail(stage, $"Canonical 검증 이슈 {issues.Count}건: " + string.Join("; ", issues.Take(10)));

            stage = V2BuildStage.Counts;
            var counts = CanonicalDataGenerator.CountRecords(rb.Data);
            var countDiff = CountDifferences(expected.LogicalRecordCounts, counts);
            if (countDiff.Count > 0) throw Fail(stage, "논리 건수 불일치: " + string.Join("; ", countDiff));
            var physDiff = DictionaryDifferences(builder.ExpectedPhysicalCounts(counts), rb.PhysicalCounts);
            if (physDiff.Count > 0) throw Fail(stage, "물리 건수 불일치: " + string.Join("; ", physDiff));

            stage = V2BuildStage.Hash;
            string hash = CanonicalStateHash.Compute(rb.Data);
            if (hash != expected.CanonicalStateHash) throw Fail(stage, $"CanonicalStateHash 불일치: 기대 {expected.CanonicalStateHash}, 실제 {hash}");

            stage = s;
            return new Verified { ReadBack = rb, Hash = hash, PhysicalCounts = rb.PhysicalCounts };
        }

        /// <summary>디렉터리에 기대 파일만 있는지 확인한다 (journal/WAL/LiteDB 로그 등 부가 파일 금지).</summary>
        static void CheckFiles(string dir, string[] expectedNames, V2StorageFormat format, DataShape shape, bool allowUnityMetadata = false)
        {
            // Unity는 StreamingAssets에 발행한 DB와 Manifest 옆에 .meta를 생성한다.
            var metadata = allowUnityMetadata ? expectedNames.Select(name => name + ".meta").ToArray() : Array.Empty<string>();
            var actual = Directory.GetFileSystemEntries(dir)
                .Where(path => !metadata.Contains(Path.GetFileName(path), StringComparer.Ordinal) || !File.Exists(path))
                .Select(Path.GetFileName).OrderBy(name => name, StringComparer.Ordinal).ToArray();
            var expected = expectedNames.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            if (!actual.SequenceEqual(expected))
                throw new V2ArtifactException(V2BuildStage.Files, format, shape,
                    $"디렉터리 파일 불일치: 기대 [{string.Join(", ", expected)}], 실제 [{string.Join(", ", actual)}]");
        }

        static List<string> CountDifferences(LogicalRecordCounts expected, LogicalRecordCounts actual)
        {
            var diff = new List<string>();
            if (expected == null || actual == null) { diff.Add("LogicalRecordCounts 없음"); return diff; }
            foreach (var f in typeof(LogicalRecordCounts).GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (!Equals(f.GetValue(expected), f.GetValue(actual))) diff.Add($"{f.Name}: 기대 {f.GetValue(expected)}, 실제 {f.GetValue(actual)}");
            return diff;
        }

        static List<string> DictionaryDifferences(Dictionary<string, long> expected, Dictionary<string, long> actual)
        {
            var diff = new List<string>();
            if (expected == null || actual == null) { diff.Add("물리 건수 없음"); return diff; }
            foreach (var key in expected.Keys.Union(actual.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                bool e = expected.TryGetValue(key, out var ev), a = actual.TryGetValue(key, out var av);
                if (!e || !a || ev != av) diff.Add($"{key}: 기대 {(e ? ev.ToString() : "-")}, 실제 {(a ? av.ToString() : "-")}");
            }
            return diff;
        }
    }
}
