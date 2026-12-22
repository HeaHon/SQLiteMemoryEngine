using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Windows x64 Standalone(Mono) 빌드 진입점. 빌드는 최종 실험 씬만 명시적으로 선택하고, 사용자 지정 경로(-sme8BuildRoot)에 만든다.
///   Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchPhase8Build.BuildWindows -sme8BuildRoot &lt;고유 빌드 경로&gt; -logFile &lt;빌드 로그&gt;
/// 종료 코드: 0 = 성공, 1 = 빌드 실패, 2 = 인자/입력 오류.
/// </summary>
public static class ResearchPhase8Build
{
    public static void BuildWindows()
    {
        int code = 2;
        try
        {
            var args = Environment.GetCommandLineArgs(); int i = Array.IndexOf(args, "-sme8BuildRoot");
            if (i < 0 || i + 1 >= args.Length) throw new ArgumentException("-sme8BuildRoot 필요");
            string root = Path.GetFullPath(args[i + 1]);
            if (root.Replace('\\', '/').IndexOf("/Assets", StringComparison.OrdinalIgnoreCase) >= 0 || Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length > 0) throw new ArgumentException("빌드 경로는 Assets 밖의 빈(또는 새) 경로여야 함: " + root);
            if (!File.Exists(ResearchPhase8SceneBuilder.ScenePath)) throw new FileNotFoundException("씬 없음: " + ResearchPhase8SceneBuilder.ScenePath);
            Directory.CreateDirectory(root);
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            string exe = Path.Combine(root, "ResearchExperiment.exe");
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { ResearchPhase8SceneBuilder.ScenePath }, locationPathName = exe, target = BuildTarget.StandaloneWindows64, options = BuildOptions.None });
            var s = report.summary;
            var j = new JObject
            {
                ["Result"] = s.result.ToString(), ["Exe"] = exe, ["TotalSizeBytes"] = (long)s.totalSize, ["TotalErrors"] = s.totalErrors, ["TotalWarnings"] = s.totalWarnings, ["BuildSeconds"] = s.totalTime.TotalSeconds,
                ["UnityVersion"] = Application.unityVersion, ["ScriptingBackend"] = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone).ToString(), ["ApiCompatibility"] = PlayerSettings.GetApiCompatibilityLevel(NamedBuildTarget.Standalone).ToString(),
                ["Development"] = EditorUserBuildSettings.development, ["Scenes"] = new JArray(ResearchPhase8SceneBuilder.ScenePath), ["BuildGuid"] = s.guid.ToString(),
                ["Plugins"] = new JArray(report.GetFiles().Where(f => f.path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && (f.path.Contains("e_sqlite3") || f.path.Contains("rocksdb") || f.path.Contains("LiteDB") || f.path.Contains("sqlite-net") || f.path.Contains("Newtonsoft") || f.path.Contains("Unity.InputSystem"))).Select(f => f.path.Replace('\\', '/'))),
                ["Errors"] = new JArray(report.steps.SelectMany(st => st.messages).Where(m => m.type == LogType.Error || m.type == LogType.Exception).Select(m => m.content).Take(30)),
            };
            if (s.result == BuildResult.Succeeded)
            {
                // RocksDbSharp uses the NuGet runtime layout, whereas Unity gathers native plugins under Plugins/x86_64.
                // Package the same native DLL in its expected managed assembly-relative lookup directory.
                string dataDir = Path.Combine(root, "ResearchExperiment_Data");
                string native = Path.Combine(dataDir, "Plugins", "x86_64", "rocksdb.dll");
                string sidecar = Path.Combine(dataDir, "Managed", "runtimes", "win-x64", "native", "rocksdb.dll");
                if (!File.Exists(native)) throw new FileNotFoundException("RocksDB Windows x64 plugin missing", native);
                Directory.CreateDirectory(Path.GetDirectoryName(sidecar)); File.Copy(native, sidecar);
                string sha = SQLiteMemoryEngine.ResearchIntegration.Hashing.Sha256File(native);
                if (SQLiteMemoryEngine.ResearchIntegration.Hashing.Sha256File(sidecar) != sha) throw new IOException("RocksDB runtime copy hash mismatch");
                j["RocksDbNativePath"] = sidecar; j["RocksDbNativeSha256"] = sha; j["AdditionalNativeBytes"] = new FileInfo(sidecar).Length;
            }
            File.WriteAllText(Path.Combine(root, "build-report.json"), j.ToString());
            Debug.Log("[Phase8Build] " + s.result + " → " + exe + " (" + s.totalSize + " bytes)");
            code = s.result == BuildResult.Succeeded ? 0 : 1;
        }
        catch (Exception ex) { Debug.LogError("[Phase8Build] " + ex); code = 2; }
        if (Application.isBatchMode) EditorApplication.Exit(code);
    }
}
