using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SQLiteMemoryEngine.ResearchIntegration;
using SQLiteMemoryEngine.ResearchB;
using SQLiteMemoryEngine.ResearchData.Canonical;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Phase 8 통합 Runner 배치 어댑터. 실제 실행은 Player 호환 런타임(ResearchIntegration)이 수행한다. 실행:
///   Unity -batchmode -nographics -projectPath &lt;격리 프로젝트&gt; -executeMethod ResearchPhase8Validation.RunPhase8
///     -sme8DataRoot &lt;V2 발행 루트(읽기 전용)&gt; -sme8ReportRoot &lt;독립 증적 경로&gt; [-sme8Mode Verify|Measure|VerifyAndMeasure] [-sme8Profile Smoke|Quick|Coverage]
///     [-sme8Studies A,B,C] [-sme8BudgetSeconds 180] [-sme8Scales S100] [-sme8Complexities C3_High] [-sme8Engines ...] [-sme8Shapes ...] [-sme8Strategies ...] [-sme8Cases ...]
///     [-sme8ResumeRun &lt;이전 Run 경로&gt;] [-sme8Regression true]
/// 종료 코드: 0 = 통과, 1 = 실패, 2 = 입력/예외 오류, 3 = Timeout/NotStarted/Missing/Cancelled 존재.
/// </summary>
public static class ResearchPhase8Validation
{
    static readonly StringBuilderLog L = new StringBuilderLog();
    sealed class StringBuilderLog { public readonly System.Text.StringBuilder Sb = new System.Text.StringBuilder(); }

    static void Log(string m) { L.Sb.AppendLine(m); Debug.Log(m); }

    public static void RunPhase8()
    {
        int exit = 2;
        try { exit = Execute(Environment.GetCommandLineArgs()); }
        catch (Exception ex) { Debug.LogError("[Phase8] 입력/예외 오류: " + ex); exit = 2; }
        Debug.Log("[Phase8] 종료 코드 " + exit);
        if (Application.isBatchMode) EditorApplication.Exit(exit);
    }

    static int Execute(string[] args)
    {
        var o = ExperimentOptions.Parse(args, out string mode);
        if (string.IsNullOrEmpty(o.DataRoot) || string.IsNullOrEmpty(o.ReportRoot)) throw new ArgumentException("-sme8DataRoot, -sme8ReportRoot 필요");
        if (!Directory.Exists(o.DataRoot)) throw new DirectoryNotFoundException("DataRoot 없음: " + o.DataRoot);
        var env = RunEnvironment.Capture();
        Directory.CreateDirectory(o.ReportRoot);
        string scratch = Path.Combine(Path.GetTempPath(), "sme8-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(scratch);
        var summary = new JObject { ["Env"] = JObject.FromObject(env), ["Options"] = JObject.FromObject(new { o.Profile, o.Mode, o.DataRoot, o.ReportRoot, o.BudgetSeconds, Studies = o.Studies.ToArray() }) };
        int failures = 0;

        var self = ExperimentSelfTest.Run(scratch);
        Log($"[Phase8] SelfTest(Writer·통계·옵션·경계·검산기): {(self.Count == 0 ? "통과" : "실패 " + self.Count)}");
        foreach (var e in self) Log("  [FAIL] " + e);
        summary["SelfTest"] = new JArray(self); failures += self.Count;

        if (o.Regression)
        {
            var reg = RunControlRegression(o, env);
            reg.AddRange(RunLiveInspectorRegression(o));
            summary["ControlRegression"] = new JArray(reg.Select(x => (JToken)x)); failures += reg.Count(x => !x.StartsWith("OK:"));
            foreach (var r in reg) Log("[Phase8] " + r);
        }

        var plan = ExperimentPlanner.Build(o);
        Log($"[Phase8] 계획 {plan.Rows.Count}행 (A {plan.Rows.Count(r => r.Study == "A")}, B {plan.Rows.Count(r => r.Study == "B")}, C {plan.Rows.Count(r => r.Study == "C")}) PlanHash {plan.PlanHash.Substring(0, 12)}");
        var runner = new ExperimentRunner(plan, o, env) { LogSink = Log };
        int code = runner.Run();
        var audit = ResultAuditor.Audit(runner.RunDir);
        Log($"[Phase8] 독립 검산: {(audit.Count == 0 ? "통과" : "실패 " + audit.Count)} — {runner.RunDir}");
        foreach (var e in audit.Take(10)) Log("  [FAIL] " + e);
        failures += audit.Count;
        var selected = ExperimentWriter.SelectAttempts(runner.Attempts);
        summary["RunDir"] = runner.RunDir; summary["RunId"] = plan.RunId; summary["Counts"] = ExperimentWriter.StatusCounts(selected); summary["Audit"] = new JArray(audit); summary["RunnerExit"] = code;
        File.WriteAllText(Path.Combine(runner.RunDir, "phase8-validation.json"), summary.ToString(Formatting.Indented));
        if (failures > 0) return 1;
        return code;
    }

    /// <summary>예산 초과·취소·Missing·재개(성공/변조/환경 불일치)를 실제 작은 계획으로 확인한다.</summary>
    static List<string> RunControlRegression(ExperimentOptions baseOptions, RunEnvironment env)
    {
        var res = new List<string>();
        void Ok(bool cond, string what) => res.Add((cond ? "OK: " : "FAIL: ") + what);
        string root = Path.Combine(Path.GetTempPath(), "sme8-regression-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            ExperimentOptions Small(string reportName, string dataRoot = null)
            {
                var o = new ExperimentOptions
                {
                    DataRoot = dataRoot ?? baseOptions.DataRoot, ReportRoot = Path.Combine(root, reportName), Profile = "Smoke", Mode = "VerifyAndMeasure", BudgetSeconds = 120, Seed = baseOptions.Seed,
                    Studies = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A", "B" }, Scales = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "S100" },
                    Complexities = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "C3_High" },
                    Engines = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SQLiteNative/Relational", "Collection" },
                    Cases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "A-02", "H03" },
                };
                return o;
            }

            // 1) 예산 0 → 전부 NotStarted, 계획 행 보존, 종료 코드 3
            var o1 = Small("budget"); var p1 = ExperimentPlanner.Build(o1); p1.BudgetSeconds = 0;
            var r1 = new ExperimentRunner(p1, o1, env); int c1 = r1.Run();
            Ok(c1 == 3 && r1.Attempts.Count == p1.Rows.Count && r1.Attempts.All(a => a.Status == ExpStatus.NotStarted), $"예산 0 → 모두 NotStarted·계획 보존·종료 코드 3 (실제 {c1})");

            // 2) 첫 조합 완료 직후 취소 → 나머지 Cancelled
            var o2 = Small("cancel"); var p2 = ExperimentPlanner.Build(o2); var r2 = new ExperimentRunner(p2, o2, env);
            r2.Progress = pr => { if (pr.Done >= 1) r2.Cancel(); };
            int c2 = r2.Run();
            Ok(c2 == 3 && r2.Attempts.Count == p2.Rows.Count && r2.Attempts[0].Status != ExpStatus.Cancelled && r2.Attempts.Skip(1).All(a => a.Status == ExpStatus.Cancelled), $"취소 → 첫 조합 이후 Cancelled (실제 {string.Join(",", r2.Attempts.Select(a => a.Status))})");

            // 3) 없는 입력 루트 → Missing (자동 생성 안 함)
            string empty = Path.Combine(root, "empty"); Directory.CreateDirectory(empty);
            var o3 = Small("missing", empty); var p3 = ExperimentPlanner.Build(o3); var r3 = new ExperimentRunner(p3, o3, env); int c3 = r3.Run();
            Ok(c3 == 3 && r3.Attempts.All(a => a.Status == ExpStatus.Missing) && Directory.GetFileSystemEntries(empty).Length == 0, $"입력 없음 → Missing, DataRoot에 쓰기 없음 (실제 {c3})");

            // 4) 정상 실행 후 같은 계획 재개 → 전부 재사용
            var o4 = Small("full"); var p4 = ExperimentPlanner.Build(o4); var r4 = new ExperimentRunner(p4, o4, env); int c4 = r4.Run();
            Ok(c4 == 0 && r4.Attempts.All(a => a.Status == ExpStatus.Pass), $"작은 계획 정상 실행 (실제 {c4}: {string.Join(",", r4.Attempts.Select(a => a.Status))})");
            var o5 = Small("resume"); o5.ResumeRun = r4.RunDir; var p5 = ExperimentPlanner.Build(o5); var r5 = new ExperimentRunner(p5, o5, env); int c5 = r5.Run();
            Ok(c5 == 0 && r5.Attempts.All(a => a.Reused) && r5.Attempts.Sum(a => a.Samples.Count) == r4.Attempts.Sum(a => a.Samples.Count), $"같은 계획·환경 재개 → 전부 재사용, 표본 수 동일 (재사용 {r5.Attempts.Count(a => a.Reused)}/{r5.Attempts.Count})");
            Ok(ResultAuditor.Audit(r5.RunDir).Count == 0, "재개 Run 독립 검산 통과");

            // 5) 이전 시도의 samples.csv 변조 → 재사용 거부(재실행)
            string tamperedSrc = Path.Combine(root, "tampered-prior"); CopyDir(r4.RunDir, tamperedSrc);
            var first = Directory.GetFiles(Path.Combine(tamperedSrc, "attempts"), "samples.csv", SearchOption.AllDirectories).First(f => File.ReadAllLines(f).Length > 2);
            var altered = File.ReadAllLines(first); altered[1] = altered[1].Replace(",true,", ",false,"); File.WriteAllLines(first, altered);
            var o6 = Small("resume-tampered"); o6.ResumeRun = tamperedSrc; var p6 = ExperimentPlanner.Build(o6); var r6 = new ExperimentRunner(p6, o6, env); r6.Run();
            Ok(r6.Attempts.Count(a => a.Reused) == r4.Attempts.Count - 1 && r6.Attempts.All(a => a.Status == ExpStatus.Pass), $"표본 파일 변조 → 해당 조합만 재실행 (재사용 {r6.Attempts.Count(a => a.Reused)}/{r6.Attempts.Count})");

            // 동일한 표본 건수라도 값이 바뀌면 재사용 거부.
            string planSrc = Path.Combine(root,"plan-prior"); CopyDir(r4.RunDir,planSrc);
            var planFile = Path.Combine(planSrc,"run-plan.json"); var changedPlan = JObject.Parse(File.ReadAllText(planFile)); changedPlan["DataRoot"] = empty; File.WriteAllText(planFile,changedPlan.ToString());
            var planOpt = Small("resume-root"); planOpt.ResumeRun=planSrc; var planRunner=new ExperimentRunner(ExperimentPlanner.Build(planOpt),planOpt,env); planRunner.Run();
            Ok(planRunner.Attempts.All(a => !a.Reused),"DataRoot 불일치 → 재사용 거부");
            // 6) 환경 식별자 불일치 → 재사용 없음
            string envSrc = Path.Combine(root, "env-prior"); CopyDir(r4.RunDir, envSrc);
            var planJson = JObject.Parse(File.ReadAllText(Path.Combine(envSrc, "run-plan.json"))); planJson["EnvId"] = "0000000000000000"; File.WriteAllText(Path.Combine(envSrc, "run-plan.json"), planJson.ToString());
            var o7 = Small("resume-env"); o7.ResumeRun = envSrc; var p7 = ExperimentPlanner.Build(o7); var r7 = new ExperimentRunner(p7, o7, env); r7.Run();
            Ok(r7.Attempts.All(a => !a.Reused), "환경 식별자 불일치 → 이전 증적 재사용 안 함");

            // 7) 기존 RunId 디렉터리 덮어쓰기 거부
            bool refused = false; try { var dup = new ExperimentRunner(p4, o4, env); dup.Run(); } catch (IOException) { refused = true; }
            Ok(refused, "기존 RunId 디렉터리 재사용·덮어쓰기 거부");
        }
        catch (Exception ex) { res.Add("FAIL: 제어 회귀 예외 " + ex.GetType().Name + ": " + ex.Message); }
        finally { try { Directory.Delete(root, true); } catch { } }
        return res;
    }

    static List<string> RunLiveInspectorRegression(ExperimentOptions options)
    {
        var checks = new List<string>();
        var data = new ExperimentData(options.DataRoot,Path.Combine(Path.GetTempPath(),"sme8-inspector-"+Guid.NewGuid().ToString("N")));
        foreach (var config in new[] { ("Collection","Canonical"),("OptimizedCollection","Canonical"),("SQLiteNative","Relational"),("LiteDB","Document") })
        {
            try
            {
                var stores = EngineCatalog.IsCanonical(config.Item1) ? new (SQLiteMemoryEngine.ResearchData.Storage.V2StorageFormat,DataShape)[0] : new[]{EngineCatalog.StoreOf(config.Item1,config.Item2)};
                var ds=data.Open(DataScale.S100,DataComplexity.C3_High,DistributionProfile.FixedV1,stores);
                using var play=PlaySession.Open(data,ds,config.Item1,config.Item2,null);
                var inspect=(ILiveInspector)play.Session;
                string model=inspect.Models().First(n=>n=="Entity"||n=="v2_entity_state"||n=="v2_entities");
                int id=play.ActiveIds.First(x=>play.Read(x).Hp>0); string hash=play.StateHash(out _); string page=inspect.Page(model,0,10);
                play.ManualBoundary("Begin"); var record=play.ManualCommand("Damage",new[]{PlaySession.Damage(id,1)});string changed=inspect.Page(model,0,10);
                play.ManualBoundary("Rollback"); string restored=inspect.Page(model,0,10);
                bool ok=record.Committed&&page!=changed&&page==restored&&play.StateHash(out int issues)==hash&&issues==0;
                checks.Add((ok?"OK: ":"FAIL: ")+config.Item1+" 실제 Entity 페이지 미커밋 변경/롤백/해시 "+model);
            }
            catch(Exception ex){checks.Add("FAIL: "+config.Item1+" 관찰 회귀 "+ex.Message);}
        }
        return checks;
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }
}
