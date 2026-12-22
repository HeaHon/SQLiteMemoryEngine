using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    /// <summary>
    /// 독립 검산기: Writer/StatSummary를 호출하지 않고 samples.csv·summary.csv·run-manifest.json만 다시 읽어 집계를 재계산한다.
    /// 파일 SHA-256, 표본 수, 평균·분위수(nearest-rank)·처리량, 유효 표본 제외, 상태 집계를 확인한다.
    /// </summary>
    public static class ResultAuditor
    {
        public static List<string> Audit(string runDir)
        {
            var errors = new List<string>();
            string manifestPath = Path.Combine(runDir, "run-manifest.json");
            if (!File.Exists(manifestPath)) { errors.Add("run-manifest.json 없음"); return errors; }
            var manifest = JObject.Parse(File.ReadAllText(manifestPath));
            foreach (var f in manifest["Files"])
            {
                string p = Path.Combine(runDir, (string)f["Path"]);
                if (!File.Exists(p)) { errors.Add("목록의 파일 없음: " + f["Path"]); continue; }
                if (Hashing.Sha256File(p) != (string)f["Sha256"]) errors.Add("SHA-256 불일치: " + f["Path"]);
                if (new FileInfo(p).Length != (long)f["Bytes"]) errors.Add("크기 불일치: " + f["Path"]);
            }
            var samples = ReadCsv(Path.Combine(runDir, "samples.csv"), errors); var summary = ReadCsv(Path.Combine(runDir, "summary.csv"), errors);
            if (samples == null || summary == null) return errors;
            var seen = new HashSet<string>();
            foreach (var s in samples) if (!seen.Add(s["SampleId"])) errors.Add("중복 SampleId " + s["SampleId"]);

            foreach (var row in summary)
            {
                var mine = samples.Where(s => s["AttemptId"] == row["AttemptId"] && s["Section"] == row["Section"] && s["Step"] == "Measured").ToList();
                var valid = mine.Where(s => s["Valid"] == "true").Select(s => double.Parse(s["Ms"], CultureInfo.InvariantCulture)).OrderBy(x => x).ToArray();
                string id = row["CombinationId"] + "/" + row["Section"];
                if (int.Parse(row["ValidSamples"], CultureInfo.InvariantCulture) != valid.Length) errors.Add($"{id}: 유효 표본 수 {row["ValidSamples"]} ≠ 재계산 {valid.Length}");
                if (int.Parse(row["InvalidSamples"], CultureInfo.InvariantCulture) != mine.Count - valid.Length) errors.Add($"{id}: 무효 표본 수 불일치");
                if (valid.Length == 0) { foreach (var c in new[] { "MinMs", "AvgMs", "P50Ms", "P95Ms", "P99Ms" }) if (row[c].Length != 0) errors.Add($"{id}: n=0인데 {c} 값 존재"); continue; }
                void Eq(string col, double want) { if (row[col].Length == 0 || !Close(double.Parse(row[col], CultureInfo.InvariantCulture), want)) errors.Add($"{id}: {col} {row[col]} ≠ 재계산 {want:R}"); }
                Eq("MinMs", valid[0]); Eq("MaxMs", valid[valid.Length - 1]); Eq("AvgMs", valid.Sum() / valid.Length); Eq("TotalMs", valid.Sum());
                Eq("P50Ms", valid[Math.Min(valid.Length - 1, Math.Max(0, (int)Math.Ceiling(0.50 * valid.Length) - 1))]);
                Eq("P95Ms", valid[Math.Min(valid.Length - 1, Math.Max(0, (int)Math.Ceiling(0.95 * valid.Length) - 1))]);
                Eq("P99Ms", valid[Math.Min(valid.Length - 1, Math.Max(0, (int)Math.Ceiling(0.99 * valid.Length) - 1))]);
                if (valid.Length > 1) { double m = valid.Average(); Eq("StdDevMs", Math.Sqrt(valid.Sum(x => (x - m) * (x - m)) / (valid.Length - 1))); }
                else if (row["StdDevMs"].Length != 0) errors.Add($"{id}: n=1의 표준편차는 비어 있어야 함");
                var validRows = mine.Where(s => s["Valid"] == "true").ToList();
                if (validRows.All(s => s["OperationCount"].Length > 0) && row["OpsPerSec"].Length > 0)
                    Eq("OpsPerSec", validRows.Sum(s => long.Parse(s["OperationCount"], CultureInfo.InvariantCulture)) / (valid.Sum() / 1000.0));
                foreach (var s in validRows) if (long.Parse(s["StopwatchFrequency"], CultureInfo.InvariantCulture) <= 0) errors.Add("StopwatchFrequency가 0 이하");
            }
            // verification.json의 상태 합계가 manifest Counts와 같은지
            var ver = JArray.Parse(File.ReadAllText(Path.Combine(runDir, "verification.json")));
            foreach (var kv in (JObject)manifest["Counts"])
                if (Enum.TryParse<ExpStatus>(kv.Key, out _) && ver.Count(v => (string)v["Status"] == kv.Key) != (int)kv.Value) errors.Add("상태 집계 불일치: " + kv.Key);
            return errors;
        }

        static bool Close(double a, double b) => Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Max(Math.Abs(a), Math.Abs(b)));

        static List<Dictionary<string, string>> ReadCsv(string path, List<string> errors)
        {
            if (!File.Exists(path)) { errors.Add("파일 없음: " + Path.GetFileName(path)); return null; }
            var rows = Csv.Parse(File.ReadAllText(path)); if (rows.Count == 0) { errors.Add("빈 CSV: " + path); return null; }
            var header = rows[0]; var list = new List<Dictionary<string, string>>();
            foreach (var r in rows.Skip(1))
            {
                if (r.Length != header.Length) { errors.Add($"{Path.GetFileName(path)}: 열 수 {r.Length} ≠ 헤더 {header.Length}"); continue; }
                list.Add(Enumerable.Range(0, header.Length).ToDictionary(i => header[i], i => r[i]));
            }
            return list;
        }
    }

    /// <summary>데이터셋이 필요 없는 Writer·통계·옵션·경계 회귀. Editor 배치와 Player 자동 실행이 같은 항목을 검사한다.</summary>
    public static class ExperimentSelfTest
    {
        public static List<string> Run(string scratch)
        {
            var errors = new List<string>();
            void Check(bool ok, string what) { if (!ok) errors.Add(what); }
            string T(Action f) { try { f(); return null; } catch (Exception ex) { return ex.GetType().Name; } }

            // CSV: 쉼표·따옴표·개행·한글·Int64·null·0·false 왕복
            var cells = new object[] { "한글,쉼표", "따옴표\"끝", "줄\n바꿈", long.MaxValue.ToString(CultureInfo.InvariantCulture), null, 0, false, 1.5, ulong.MaxValue };
            var back = Csv.Parse(Csv.Line(cells) + "\r\n");
            Check(back.Count == 1 && back[0].Length == cells.Length, "CSV 왕복 열 수");
            if (back.Count == 1 && back[0].Length == cells.Length)
                Check(back[0][0] == "한글,쉼표" && back[0][1] == "따옴표\"끝" && back[0][2] == "줄\n바꿈" && back[0][3] == "9223372036854775807" && back[0][4] == "" && back[0][5] == "0" && back[0][6] == "false" && back[0][7] == "1.5" && back[0][8] == "18446744073709551615", "CSV 값 보존(null≠0≠false, Int64/UInt64)");

            // 통계: nearest-rank
            var st = StatSummary.Of(Enumerable.Range(1, 10).Select(i => new Sample { Ms = i, Ticks = i, Frequency = 1000, Ops = 1 }));
            Check(st.N == 10 && st.P50 == 5 && st.P95 == 10 && st.P99 == 10 && st.Min == 1 && st.Max == 10 && Math.Abs(st.Avg.Value - 5.5) < 1e-12, "nearest-rank 분위수·평균");
            Check(StatSummary.Of(new Sample[0]).P50 == null, "n=0은 null");
            Check(StatSummary.Of(new[] { new Sample { Ms = 3 } }).StdDev == null, "n=1 표준편차 null");
            var withInvalid = StatSummary.Of(new[] { new Sample { Ms = 1 }, new Sample { Ms = 999, Valid = false }, new Sample { Ms = 3, Step = "Warmup" } });
            Check(withInvalid.N == 1 && withInvalid.Max == 1, "무효·워밍업 표본은 통계 제외");

            // 옵션·경계
            Check(T(() => { ExperimentOptions.Parse(new[] { "-sme8Bogus", "x" }, out _); }) != null, "알 수 없는 -sme8 인자 거부");
            Check(T(() => { ExperimentOptions.Parse(new[] { "-sme8Studies", "D" }, out _); }) != null, "잘못된 연구 거부");
            Check(T(() => { ExperimentOptions.Parse(new[] { "-sme8BudgetSeconds", "0" }, out _); }) != null, "예산 0 거부");
            Check(T(() => ExperimentPlanner.Build(new ExperimentOptions { Engines = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Nope" } })) != null, "알 수 없는 엔진 거부");
            Check(T(() => ExperimentPlanner.Build(new ExperimentOptions { Cases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ZZZ" } })) != null, "0개 계획 거부");
            string data = Path.Combine(scratch, "data"); Directory.CreateDirectory(data);
            Check(T(() => ExperimentRunner.ValidateOutput(Path.Combine(data, "out"), data)) != null, "DataRoot 하위 출력 거부");
            Check(T(() => ExperimentRunner.ValidateOutput(data, data)) != null, "DataRoot와 같은 출력 거부");
            Check(T(() => ExperimentRunner.ValidateOutput(Path.Combine(scratch, "Assets", "x"), data)) != null, "Assets 하위 출력 거부");
            Check(T(() => ExperimentRunner.ValidateOutput(Path.Combine(scratch, "ok"), data)) == null, "독립 출력 경로 허용");

            // 계획: 같은 입력 → 같은 PlanHash/CombinationId, 엔진·Shape가 다르면 다른 ID
            var o = new ExperimentOptions { DataRoot = data, ReportRoot = scratch };
            var p1 = ExperimentPlanner.Build(o); var p2 = ExperimentPlanner.Build(o);
            Check(p1.PlanHash == p2.PlanHash && p1.Rows.Select(r => r.CombinationId).SequenceEqual(p2.Rows.Select(r => r.CombinationId)), "PlanHash/CombinationId 결정론");
            Check(p1.Rows.Select(r => r.CombinationId).Distinct().Count() == p1.Rows.Count, "CombinationId 유일");
            var v1 = new ExperimentOptions { DataRoot=data,ReportRoot=scratch,DataVersion="V1",Studies=new HashSet<string>{"A"},Cases=new HashSet<string>{"V1-A"},Engines=new HashSet<string>{"RocksDB"},Shapes=new HashSet<string>{"Relational"} };
            Check(ExperimentPlanner.Build(v1).Rows.All(r=>r.DataVersion=="V1"&&r.Engine=="RocksDB"),"V1 RocksDB 계획");
            Check(p1.Rows.Any(r => r.Study == "A") && p1.Rows.Any(r => r.Study == "B") && p1.Rows.Any(r => r.Study == "C"), "A/B/C 계획 행 존재");

            // 상태 → 종료 코드
            AttemptResult At(ExpStatus s) => new AttemptResult { Row = new PlanRow { Study = "A", Case = "x" }.Seal(), Status = s };
            Check(ExperimentRunner.ExitCode(new[] { At(ExpStatus.Pass), At(ExpStatus.Unsupported) }) == 0, "종료 코드 0");
            Check(ExperimentRunner.ExitCode(new[] { At(ExpStatus.Pass), At(ExpStatus.Fail) }) == 1, "종료 코드 1");
            Check(ExperimentRunner.ExitCode(new[] { At(ExpStatus.Pass), At(ExpStatus.NotStarted) }) == 3, "종료 코드 3");

            // Writer → 독립 검산기 → 변조 거부
            try
            {
                var plan = new ExperimentPlan { RunId = "selftest", Profile = "Smoke", Mode = "VerifyAndMeasure", DataRoot = data, BudgetSeconds = 1 };
                var attempts = new List<AttemptResult>();
                for (int k = 0; k < 3; k++)
                {
                    var row = new PlanRow { Study = k == 0 ? "A" : k == 1 ? "B" : "C", Case = "T" + k, Engine = k == 1 ? "Collection" : "SQLiteNative", Shape = "Relational", Scale = "S100", Complexity = "C3_High" }.Seal(); plan.Rows.Add(row);
                    var a = new AttemptResult { Row = row, AttemptId = "At" + k, Status = k == 2 ? ExpStatus.Fail : ExpStatus.Pass, Verified = k != 2, Reason = k == 2 ? "한글,\"사유\"\n줄" : "", StartUtc = DateTime.UtcNow, EndUtc = DateTime.UtcNow, Measured = true };
                    for (int i = 0; i < 7 + k; i++) { var s = Sample.FromTicks(1000 + i * 137 + k, 1000000, i); s.Ops = 2; s.Section = k == 0 ? "" : i % 2 == 0 ? "phase-A" : "phase-B"; if (k == 2 && i == 3) { s.Valid = false; s.FailureReason = "불일치"; } a.Samples.Add(s); }
                    attempts.Add(a);
                }
                plan.Seal();
                string dir = Path.Combine(scratch, "writer");
                ExperimentWriter.WriteAll(dir, plan, attempts, RunEnvironment.Capture(), null, "log");
                Check(attempts[2].ValidSamples==0&&!attempts[2].Measured,"실패 시도의 전체 표본 격리");
                Check(ExperimentWriter.SummaryRows(plan,attempts).Count(r=>(string)r[6]=="T1") == 2,"독립 섹션별 집계");
                var audit = ResultAuditor.Audit(dir); Check(audit.Count == 0, "독립 검산기 통과: " + string.Join("; ", audit.Take(3)));
                Check(T(() => ExperimentWriter.AtomicWrite(Path.Combine(dir, "samples.csv"), "x")) != null, "기존 결과 파일 덮어쓰기 거부");
                string samplesPath = Path.Combine(dir, "summary.csv"); string txt = File.ReadAllText(samplesPath);
                File.WriteAllText(samplesPath, txt.Replace(",SQLiteNative,Relational,", ",SQLiteNative,Relational,"));
                File.WriteAllText(Path.Combine(dir, "samples.csv"), File.ReadAllText(Path.Combine(dir, "samples.csv")).Replace("1000,1000000", "1001,1000000"));
                Check(ResultAuditor.Audit(dir).Count > 0, "변조된 samples.csv 검출");
            }
            catch (Exception ex) { errors.Add("Writer 회귀 예외: " + ex.GetType().Name + ": " + ex.Message); }
            return errors;
        }
    }
}
