using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public sealed class BenchmarkBuildHook : IPreprocessBuildWithReport
{
    public int callbackOrder => -100;

    public void OnPreprocessBuild(BuildReport report)
    {
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-benchmarkProfile");
        if (index < 0) return;
        if (index + 1 >= args.Length || !Application.isBatchMode)
            throw new BuildFailedException("Invalid benchmark profile invocation.");
        Generate(args[index + 1]);
    }

    private static void Generate(string profile)
    {
        if (profile != "ci" && profile != "release")
            throw new BuildFailedException("Unknown benchmark profile: " + profile);
        string root = Path.Combine(Application.dataPath, "StreamingAssets");
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
            throw new BuildFailedException("Expected clean StreamingAssets; refusing to overwrite data.");

        var request = new BenchmarkGenerationRequest
        {
            Formats = TargetFormat.SQLite_NativeC | TargetFormat.SQLite_ORM |
                      TargetFormat.RocksDB | TargetFormat.LiteDB,
            Shapes = TargetShape.All,
            Scales = profile == "ci" ? TargetScale.S100 : TargetScale.All,
            Complexities = TargetComplexity.All,
            Seed = 42, MinChildrenPerEntity = 0, MaxChildrenPerEntity = 10
        };
        BenchmarkDataGenerator.ExecuteGeneration(request);
        var scales = profile == "ci" ? new[] { DataScale.S100 } :
            (DataScale[])Enum.GetValues(typeof(DataScale));
        foreach (var shape in (DataShape[])Enum.GetValues(typeof(DataShape)))
        foreach (var scale in scales)
        foreach (var complexity in (DataComplexity[])Enum.GetValues(typeof(DataComplexity)))
        foreach (var builder in BenchmarkDataGenerator.ResolveBuilders(request.Formats))
        {
            var spec = new BenchmarkDataSpec { Shape = shape, Scale = scale, Complexity = complexity };
            string path = builder.GetTargetPath(Path.Combine(root, builder.FormatName,
                spec.ShapeStr, spec.ScaleStr), spec);
            bool exists = builder.FormatName == "RocksDB"
                ? Directory.Exists(path) && File.Exists(Path.Combine(path, "CURRENT"))
                : File.Exists(path) && new FileInfo(path).Length > 0;
            if (!exists) throw new BuildFailedException("Missing generated dataset: " + path);
        }
        File.WriteAllText(Path.Combine(root, "generation.json"),
            "{\"profile\":\"" + profile + "\",\"seed\":42,\"minChildren\":0,\"maxChildren\":10,\"formats\":[\"SQLite\",\"RocksDB\",\"LiteDB\"]}");
        AssetDatabase.Refresh();
    }
}
