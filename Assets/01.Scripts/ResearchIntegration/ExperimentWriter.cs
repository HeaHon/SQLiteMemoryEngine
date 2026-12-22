using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    public sealed class RunEnvironment
    {
        public string UnityVersion, Platform, Os, Cpu, Runtime, ScriptingBackend, BuildKind, Machine, AppVersion, EnvId;
        public int Processors; public long MemoryMb; public bool Development;

        public static RunEnvironment Capture()
        {
            var e = new RunEnvironment
            {
                UnityVersion = UnityEngine.Application.unityVersion, Platform = UnityEngine.Application.platform.ToString(), Os = UnityEngine.SystemInfo.operatingSystem,
                Cpu = UnityEngine.SystemInfo.processorType, Processors = UnityEngine.SystemInfo.processorCount, MemoryMb = UnityEngine.SystemInfo.systemMemorySize,
                Runtime = Environment.Version.ToString(), AppVersion = UnityEngine.Application.version,
                BuildKind = UnityEngine.Application.isEditor ? "Editor" : "Player", Development = UnityEngine.Debug.isDebugBuild,
#if ENABLE_IL2CPP
                ScriptingBackend = "IL2CPP",
#else
                ScriptingBackend = "Mono",
#endif
            };
            // 이전 증적 재사용 가능 여부를 가르는 식별자: 코드/환경이 바뀌면 달라진다.
            e.EnvId = Hashing.Sha256Text(string.Join("|", e.UnityVersion, e.Platform, e.BuildKind, e.ScriptingBackend, e.Development, e.Cpu, e.Processors, e.MemoryMb, e.AppVersion, typeof(RunEnvironment).Assembly.ManifestModule.ModuleVersionId)).Substring(0, 16);
            return e;
        }
    }

    public static class Csv
    {
        public static string Cell(object v)
        {
            if (v == null) return "";
            string s;
            switch (v)
            {
                case bool b: s = b ? "true" : "false"; break;
                case double d: s = d.ToString("R", CultureInfo.InvariantCulture); break;
                case float f: s = f.ToString("R", CultureInfo.InvariantCulture); break;
                case IFormattable fm: s = fm.ToString(null, CultureInfo.InvariantCulture); break;
                default: s = v.ToString(); break;
            }
            if (s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0) s = "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        public static string Line(IEnumerable<object> cells) => string.Join(",", cells.Select(Cell));

        /// <summary>RFC 4180 파서 (검산기용). 따옴표 안의 쉼표·큰따옴표·개행을 복원한다.</summary>
        public static List<string[]> Parse(string text)
        {
            var rows = new List<string[]>(); var cur = new List<string>(); var sb = new StringBuilder(); bool q = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (q) { if (c == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(c); }
                else if (c == '"') q = true;
                else if (c == ',') { cur.Add(sb.ToString()); sb.Clear(); }
                else if (c == '\n' || c == '\r') { if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++; cur.Add(sb.ToString()); sb.Clear(); rows.Add(cur.ToArray()); cur = new List<string>(); }
                else sb.Append(c);
            }
            if (sb.Length > 0 || cur.Count > 0) { cur.Add(sb.ToString()); rows.Add(cur.ToArray()); }
            return rows;
        }
    }

    /// <summary>UI Export Results와 CLI가 같이 호출하는 Writer. 기존 RunId 디렉터리는 덮어쓰지 않는다.</summary>
    public static class ExperimentWriter
    {
        public const string ExporterVersion = "phase8.2";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static readonly string[] SampleHeader = { "RunId", "CombinationId", "AttemptId", "SampleId", "SampleIndex", "Step", "Section", "Valid", "FailureReason", "ElapsedTicks", "StopwatchFrequency", "Ms", "OperationCount", "RowCount", "AllocationBytes", "AllocationSupported" };
        public static readonly string[] SummaryHeader = { "RunId", "PlanHash", "CombinationId", "AttemptId", "Study", "DataVersion", "Case", "Engine", "Shape", "Strategy", "Scale", "Complexity", "Section", "Status", "ValidSamples", "InvalidSamples", "MinMs", "MaxMs", "AvgMs", "P50Ms", "P95Ms", "P99Ms", "StdDevMs", "TotalMs", "OperationCount", "OpsPerSec", "PercentileMethod" };
        public static readonly string[] StudyHeader = { "RunId", "CombinationId", "AttemptId", "Study", "DataVersion", "Case", "Engine", "Shape", "Strategy", "Scale", "Complexity", "Distribution", "Seed", "Mode", "Profile", "Warmup", "Iterations", "Status", "Verified", "Measured", "ValidSamples", "InputHash", "InitialHash", "FinalHash", "ExpectedHash", "TraceHash", "Gen0", "Gen1", "Gen2", "AllocationSupported", "AllocationNote", "Reason", "MetricsJson" };

        public static string SampleIdOf(string attemptId, int n) => attemptId + "-S" + n.ToString("D5", CultureInfo.InvariantCulture);

        public static void AtomicWrite(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllText(tmp, content, Utf8);
            if (File.Exists(path)) throw new IOException("기존 결과 파일을 덮어쓰지 않음: " + path);
            File.Move(tmp, path);
        }

        static IEnumerable<object> SampleCells(string runId, AttemptResult a, Sample s) => new object[] { runId, a.Row.CombinationId, a.AttemptId, s.SampleId, s.Index, s.Step, s.Section, s.Valid, s.FailureReason,
            s.Ticks.ToString(CultureInfo.InvariantCulture), s.Frequency.ToString(CultureInfo.InvariantCulture), s.Ms, s.Ops?.ToString(CultureInfo.InvariantCulture), s.Rows?.ToString(CultureInfo.InvariantCulture), s.AllocBytes?.ToString(CultureInfo.InvariantCulture), a.AllocationSupported };

        public static string SamplesCsv(string runId, IEnumerable<AttemptResult> attempts)
        {
            var sb = new StringBuilder(); sb.Append(Csv.Line(SampleHeader)).Append("\r\n");
            foreach (var a in attempts) foreach (var s in a.Samples) sb.Append(Csv.Line(SampleCells(runId, a, s))).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>선택된 시도 하나(조합당)만 요약한다. 섹션 단위로 나눠 표본 의미가 다른 값을 섞지 않는다.</summary>
        public static IEnumerable<object[]> SummaryRows(ExperimentPlan plan, IEnumerable<AttemptResult> selected)
        {
            foreach (var a in selected)
            {
                var sections = a.Samples.Where(s => s.Step == "Measured").Select(s => s.Section ?? "").Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (sections.Count == 0) sections.Add("");
                foreach (var sec in sections)
                {
                    var all = a.Samples.Where(s => s.Step == "Measured" && (s.Section ?? "") == sec).ToList();
                    var st = StatSummary.Of(all.Where(s => a.Status == ExpStatus.Pass && a.Verified == true));
                    yield return new object[] { plan.RunId, plan.PlanHash, a.Row.CombinationId, a.AttemptId, a.Row.Study, a.Row.DataVersion, a.Row.Case, a.Row.Engine, a.Row.Shape, a.Row.Strategy, a.Row.Scale, a.Row.Complexity, sec, a.Status.ToString(),
                        st.N, all.Count - st.N, st.Min, st.Max, st.Avg, st.P50, st.P95, st.P99, st.StdDev, st.TotalMs, st.N > 0 && all.Where(s => s.Valid).All(s => s.Ops.HasValue) ? st.Ops : (long?)null, st.ThroughputOpsPerSec, StatSummary.PercentileMethod };
                }
            }
        }

        /// <summary>조합별 선택 시도: 같은 CombinationId의 마지막 시도 하나만 summary에 사용한다 (이전 시도 이중 합산 금지).</summary>
        public static List<AttemptResult> SelectAttempts(IEnumerable<AttemptResult> all) =>
            all.GroupBy(a => a.Row.CombinationId).Select(g => g.OrderBy(a => a.StartUtc).Last()).OrderBy(a => a.Row.Study).ThenBy(a => a.Row.Case).ThenBy(a => a.Row.Engine).ThenBy(a => a.Row.Shape).ToList();

        public static JObject AttemptJson(AttemptResult a, string runId) => new JObject
        {
            ["RunId"] = runId, ["CombinationId"] = a.Row.CombinationId, ["AttemptId"] = a.AttemptId, ["Key"] = a.Row.Key(), ["Study"] = a.Row.Study, ["Case"] = a.Row.Case,
            ["Engine"] = a.Row.Engine, ["Shape"] = a.Row.Shape, ["Strategy"] = a.Row.Strategy, ["Scale"] = a.Row.Scale, ["Complexity"] = a.Row.Complexity, ["DataVersion"] = a.Row.DataVersion,
            ["Status"] = a.Status.ToString(), ["Phase"] = a.Phase.ToString(), ["Reason"] = a.Reason, ["Verified"] = a.Verified, ["Measured"] = a.Measured, ["ValidSamples"] = a.ValidSamples,
            ["SampleCount"] = a.Samples.Count, ["InputHash"] = a.InputHash, ["InitialHash"] = a.InitialHash, ["FinalHash"] = a.FinalHash, ["ExpectedHash"] = a.ExpectedHash, ["TraceHash"] = a.TraceHash,
            ["Gen0"] = a.GcGen0, ["Gen1"] = a.GcGen1, ["Gen2"] = a.GcGen2, ["AllocationSupported"] = a.AllocationSupported, ["AllocationNote"] = a.AllocationNote,
            ["StartUtc"] = a.StartUtc.ToString("O", CultureInfo.InvariantCulture), ["EndUtc"] = a.EndUtc.ToString("O", CultureInfo.InvariantCulture), ["ElapsedMs"] = a.ElapsedMs,
            ["Evidence"] = new JArray(a.Evidence), ["Metrics"] = JObject.FromObject(a.Metrics.ToDictionary(k => k.Key, k => k.Value)),
        };

        public static string StudyCsv(string runId, string study, IEnumerable<AttemptResult> selected)
        {
            var sb = new StringBuilder(); sb.Append(Csv.Line(StudyHeader)).Append("\r\n");
            foreach (var a in selected.Where(x => x.Row.Study == study))
            {
                var r = a.Row;
                sb.Append(Csv.Line(new object[] { runId, r.CombinationId, a.AttemptId, r.Study, r.DataVersion, r.Case, r.Engine, r.Shape, r.Strategy, r.Scale, r.Complexity, r.Distribution, r.Seed, r.Mode, r.Profile, r.Warmup, r.Iterations,
                    a.Status, a.Verified, a.Measured, a.ValidSamples, a.InputHash, a.InitialHash, a.FinalHash, a.ExpectedHash, a.TraceHash, a.GcGen0, a.GcGen1, a.GcGen2, a.AllocationSupported, a.AllocationNote, a.Reason,
                    JsonConvert.SerializeObject(a.Metrics) })).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>Run 결과 전체를 새 디렉터리에 쓴다. 파일마다 SHA-256을 run-manifest.json에 남긴다.</summary>
        public static string WriteAll(string runDir, ExperimentPlan plan, IReadOnlyList<AttemptResult> allAttempts, RunEnvironment env, JObject extra, string logText)
        {
            Directory.CreateDirectory(runDir);
            string runId = plan.RunId;
            foreach (var a in allAttempts.Where(a => a.Status != ExpStatus.Pass || a.Verified != true))
            {
                a.Measured = false;
                foreach (var sample in a.Samples) { sample.Valid = false; if (string.IsNullOrEmpty(sample.FailureReason)) sample.FailureReason = a.Reason; }
            }
            var selected = SelectAttempts(allAttempts);
            foreach (var a in allAttempts) for (int i = 0; i < a.Samples.Count; i++) if (a.Samples[i].SampleId == null) { a.Samples[i].SampleId = SampleIdOf(a.AttemptId, i); a.Samples[i].CombinationId = a.Row.CombinationId; a.Samples[i].AttemptId = a.AttemptId; }
            var files = new List<string>();
            // 시도 파일(attempts/…)은 실행 중 staging에서 이미 완성됐으면 그대로 두고 목록에만 추가한다.
            void Put(string name, string text) { string full = Path.Combine(runDir, name); if (!(name.StartsWith("attempts/", StringComparison.Ordinal) && File.Exists(full))) AtomicWrite(full, text); files.Add(name); }

            Put("samples.csv", SamplesCsv(runId, allAttempts));   // 재시도 포함 전체 원시 표본 (유효 여부는 Valid 열)
            var sum = new StringBuilder(); sum.Append(Csv.Line(SummaryHeader)).Append("\r\n");
            var summaryRows = SummaryRows(plan, selected).ToList();
            foreach (var row in summaryRows) sum.Append(Csv.Line(row)).Append("\r\n");
            Put("summary.csv", sum.ToString());
            var sj = new JArray(summaryRows.Select(r => { var o = new JObject(); for (int i = 0; i < SummaryHeader.Length; i++) o[SummaryHeader[i]] = r[i] == null ? JValue.CreateNull() : JToken.FromObject(r[i]); return (JToken)o; }));
            Put("summary.json", new JObject { ["RunId"] = runId, ["PlanHash"] = plan.PlanHash, ["PercentileMethod"] = StatSummary.PercentileMethod, ["Counts"] = StatusCounts(selected), ["Rows"] = sj }.ToString(Formatting.Indented));
            foreach (var st in new[] { "A", "B", "C" }) Put("research-" + st.ToLowerInvariant() + ".csv", StudyCsv(runId, st, selected));
            Put("measurements.jsonl", string.Join("\n", allAttempts.Select(a => AttemptJson(a, runId).ToString(Formatting.None))) + "\n");
            var verification = new JArray(selected.Select(a => (JToken)new JObject
            {
                ["CombinationId"] = a.Row.CombinationId, ["AttemptId"] = a.AttemptId, ["Study"] = a.Row.Study, ["Case"] = a.Row.Case, ["Engine"] = a.Row.Engine, ["Shape"] = a.Row.Shape, ["Strategy"] = a.Row.Strategy,
                ["Scale"] = a.Row.Scale, ["Complexity"] = a.Row.Complexity, ["Status"] = a.Status.ToString(), ["Verified"] = a.Verified, ["Reason"] = a.Reason, ["InputHash"] = a.InputHash,
                ["InitialHash"] = a.InitialHash, ["FinalHash"] = a.FinalHash, ["ExpectedHash"] = a.ExpectedHash, ["TraceHash"] = a.TraceHash, ["Evidence"] = new JArray(a.Evidence),
            }));
            Put("verification.json", verification.ToString(Formatting.Indented));
            var vc = new StringBuilder(); vc.Append(Csv.Line(new object[] { "RunId", "CombinationId", "AttemptId", "Study", "Case", "Engine", "Shape", "Strategy", "Scale", "Complexity", "Status", "Verified", "Reason", "InputHash", "InitialHash", "FinalHash", "ExpectedHash", "TraceHash" })).Append("\r\n");
            foreach (var a in selected) vc.Append(Csv.Line(new object[] { runId, a.Row.CombinationId, a.AttemptId, a.Row.Study, a.Row.Case, a.Row.Engine, a.Row.Shape, a.Row.Strategy, a.Row.Scale, a.Row.Complexity, a.Status, a.Verified, a.Reason, a.InputHash, a.InitialHash, a.FinalHash, a.ExpectedHash, a.TraceHash })).Append("\r\n");
            Put("verification.csv", vc.ToString());

            foreach (var a in allAttempts) Put(Path.Combine("attempts", a.Row.CombinationId, a.AttemptId, "attempt.json").Replace('\\', '/'), AttemptJson(a, runId).ToString(Formatting.Indented));
            foreach (var a in allAttempts)
            {
                foreach (string name in new[] { "samples.csv", "attempt.sha256" })
                { string rel = "attempts/" + a.Row.CombinationId + "/" + a.AttemptId + "/" + name; if (File.Exists(Path.Combine(runDir, rel))) files.Add(rel); }
            }
            var figures = ExperimentReport.Figures(selected);
            foreach (var f in figures) Put("figures/" + f.Key, f.Value);
            Put("report.md", ExperimentReport.Markdown(plan, selected, allAttempts, env, figures.Keys.ToList(), extra));
            Put("logs/run.log", logText ?? "");

            var manifest = new JObject
            {
                ["Schema"] = "run-manifest.v1", ["ExporterVersion"] = ExporterVersion, ["RunId"] = runId, ["PlanHash"] = plan.PlanHash, ["PlanVersion"] = ExperimentPlan.PlanVersion,
                ["Profile"] = plan.Profile, ["Mode"] = plan.Mode, ["DataRoot"] = plan.DataRoot, ["BudgetSeconds"] = plan.BudgetSeconds,
                ["Environment"] = JObject.FromObject(env), ["Counts"] = StatusCounts(selected), ["Combinations"] = plan.Rows.Count,
                ["PlanRows"] = new JArray(plan.Rows.Select(r => (JToken)new JObject { ["CombinationId"] = r.CombinationId, ["Key"] = r.Key(), ["Study"] = r.Study, ["Case"] = r.Case, ["Engine"] = r.Engine, ["Shape"] = r.Shape, ["Strategy"] = r.Strategy })),
                ["ColumnTypes"] = new JObject { ["Ms"] = "double (ms, InvariantCulture)", ["ElapsedTicks"] = "int64 (decimal string)", ["StopwatchFrequency"] = "int64 (ticks/s)", ["OperationCount"] = "int64|empty", ["AllocationBytes"] = "int64|empty=unsupported", ["Valid"] = "bool true|false" },
                ["Extra"] = extra ?? new JObject(),
                ["Files"] = new JArray(files.Select(f => (JToken)new JObject { ["Path"] = f, ["Sha256"] = Hashing.Sha256File(Path.Combine(runDir, f)), ["Bytes"] = new FileInfo(Path.Combine(runDir, f)).Length })),
            };
            AtomicWrite(Path.Combine(runDir, "run-manifest.json"), manifest.ToString(Formatting.Indented));
            return runDir;
        }

        public static JObject StatusCounts(IEnumerable<AttemptResult> selected)
        {
            var o = new JObject(); foreach (ExpStatus s in Enum.GetValues(typeof(ExpStatus))) o[s.ToString()] = selected.Count(a => a.Status == s);
            o["Total"] = selected.Count(); o["VerifiedPass"] = selected.Count(a => a.Verified == true); o["MeasuredValid"] = selected.Count(a => a.Measured);
            o["ValidSamples"] = selected.Sum(a => a.ValidSamples); o["TotalSamples"] = selected.Sum(a => a.Samples.Count);
            return o;
        }
    }

    public static class ExperimentReport
    {
        static string F(double? v) => v.HasValue ? v.Value.ToString("0.####", CultureInfo.InvariantCulture) : "—";

        /// <summary>비교 그룹: 같은 Study·Case·Scale·Complexity·DataVersion. 엔진별 중앙값/P95 막대 SVG를 만든다.</summary>
        public static Dictionary<string, string> Figures(IEnumerable<AttemptResult> selected)
        {
            var figs = new Dictionary<string, string>();
            var measured = selected.Where(a => a.Status == ExpStatus.Pass && a.Verified == true && a.Measured)
                .SelectMany(a => a.Samples.Where(x => x.Step == "Measured" && x.Valid).GroupBy(x => x.Section ?? "")
                    .Select(sec => (a.Row, Section: sec.Key, Stat: StatSummary.Of(sec))));
            foreach (var g in measured.GroupBy(a => (a.Row.Study, a.Row.Case, a.Row.Scale, a.Row.Complexity, a.Row.DataVersion, a.Section,
                a.Row.Strategy, a.Row.Distribution, a.Row.Seed, a.Row.WorkloadSeed, a.Row.Depth, a.Row.Turns, a.Row.CommandsPerTurn,
                a.Row.Warmup, a.Row.Iterations)))
            {
                var bars = g.Select(a => (label: $"{a.Row.Engine}/{a.Row.Shape}", st: a.Stat)).Where(x => x.st.N > 0).ToList();
                if (bars.Count == 0) continue;
                string key = g.Key.ToString();
                string name = $"{g.Key.Study}_{g.Key.Case}_{g.Key.Scale}_{Hashing.Sha256Text(key).Substring(0, 12)}.svg";
                figs[name] = BarSvg($"{g.Key.Study} {g.Key.Case} {g.Key.Scale}/{g.Key.Complexity} {g.Key.Section} {g.Key.Strategy} — median·P95 ms", bars.Select(b => (b.label, b.st.P50 ?? 0, b.st.P95 ?? 0, b.st.N)).ToList());
            }
            return figs;
        }

        static string BarSvg(string title, List<(string label, double p50, double p95, int n)> bars)
        {
            double max = Math.Max(1e-9, bars.Max(b => b.p95)); int h = 40 + bars.Count * 28 + 10, w = 820;
            var sb = new StringBuilder();
            sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{w}\" height=\"{h}\" font-family=\"sans-serif\" font-size=\"12\"><title>{Esc(title)}</title><text x=\"6\" y=\"16\" font-weight=\"bold\">{Esc(title)}</text>");
            for (int i = 0; i < bars.Count; i++)
            {
                int y = 30 + i * 28; double w50 = 420 * bars[i].p50 / max, w95 = 420 * bars[i].p95 / max;
                sb.Append($"<text x=\"6\" y=\"{y + 12}\">{Esc(bars[i].label)}</text><rect x=\"250\" y=\"{y}\" width=\"{w95.ToString("0.##", CultureInfo.InvariantCulture)}\" height=\"10\" fill=\"#c9d6ee\"/><rect x=\"250\" y=\"{y + 11}\" width=\"{w50.ToString("0.##", CultureInfo.InvariantCulture)}\" height=\"10\" fill=\"#3d6fb6\"/>");
                sb.Append($"<text x=\"{(250 + Math.Max(w50, w95) + 6).ToString("0.##", CultureInfo.InvariantCulture)}\" y=\"{y + 14}\">p50 {F(bars[i].p50)} / p95 {F(bars[i].p95)} (n={bars[i].n})</text>");
            }
            return sb.Append("</svg>").ToString();
        }

        static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

        public static string Markdown(ExperimentPlan plan, IReadOnlyList<AttemptResult> selected, IReadOnlyList<AttemptResult> all, RunEnvironment env, List<string> figures, JObject extra)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# Run {plan.RunId} — Phase 8 통합 실험 보고서\n");
            sb.AppendLine($"- PlanHash `{plan.PlanHash}`, 프로파일 **{plan.Profile}**, 모드 **{plan.Mode}**, 시간 예산 {plan.BudgetSeconds}s");
            sb.AppendLine($"- 환경: {env.BuildKind} / Unity {env.UnityVersion} / {env.Platform} / {env.ScriptingBackend} / Development={env.Development} / {env.Os} / {env.Cpu} x{env.Processors} / {env.MemoryMb}MB / EnvId `{env.EnvId}`");
            sb.AppendLine($"- 데이터 루트(읽기 전용): `{plan.DataRoot}`");
            var counts = ExperimentWriter.StatusCounts(selected);
            sb.AppendLine($"- 조합 {counts["Total"]}개: Pass {counts["Pass"]}, Fail {counts["Fail"]}, Unsupported {counts["Unsupported"]}, Missing {counts["Missing"]}, Skipped {counts["Skipped"]}, Timeout {counts["Timeout"]}, Cancelled {counts["Cancelled"]}, NotStarted {counts["NotStarted"]}");
            sb.AppendLine($"- 유효 표본 {counts["ValidSamples"]} / 전체 표본 {counts["TotalSamples"]} (정합성 불일치·Timeout·Cancelled 표본은 유효 집계 제외)\n");
            sb.AppendLine("> 이 보고서는 선택한 실험 계획의 실제 수행 범위만 설명한다. 짧은 프로파일의 P95/P99는 최대 관측값에 가깝고 논문용 안정 추정치가 아니다. V1·V2·Fixture, Editor·Player 수치는 서로 비교하지 않는다. Master가 같은 S100/S1K는 Master Scale 증가 결과로 해석하지 않는다.\n");
            foreach (var study in new[] { "A", "B", "C" })
            {
                var rows = selected.Where(a => a.Row.Study == study).ToList(); if (rows.Count == 0) continue;
                sb.AppendLine($"## 연구 {study}\n");
                sb.AppendLine("| 케이스 | 엔진/Shape | 전략 | Scale/Cx | 상태 | 검증 | n(유효) | median ms | P95 ms | P99 ms | ops/s | 기준 대비(median) | 사유 |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --: | --: | --: | --: | --: | --: | --- |");
                var summaries = ExperimentWriter.SummaryRows(plan, rows).ToList();
                foreach (var a in summaries)
                {
                    // Section is mandatory: independent phases and distinct query variants never share a statistic.
                    string label = $"{a[6]} [{a[12]}]";
                    var matching = rows.First(x => x.AttemptId == (string)a[3]);
                    var m = matching.Row;
                    var basis = summaries.FirstOrDefault(x => (string)x[12] == (string)a[12] && rows.Any(candidate => candidate.AttemptId == (string)x[3] && IsBaseline(study,candidate.Row) && candidate.Row.Case==m.Case && candidate.Row.DataVersion==m.DataVersion && candidate.Row.Scale==m.Scale && candidate.Row.Complexity==m.Complexity && candidate.Row.Seed==m.Seed && candidate.Row.Distribution==m.Distribution && candidate.Row.Strategy==m.Strategy && candidate.Row.Depth==m.Depth && candidate.Row.Turns==m.Turns && candidate.Row.CommandsPerTurn==m.CommandsPerTurn && candidate.Row.Iterations==m.Iterations && candidate.Row.Warmup==m.Warmup && (m.DataVersion!="V1"||candidate.Row.Shape==m.Shape)));
                    string ratio = basis != null && basis[19] is double baseMs && baseMs > 0 && a[19] is double currentMs ? F(currentMs/baseMs) : "—";
                    sb.AppendLine($"| {label} | {a[7]}/{a[8]} | {a[9]} | {a[10]}/{a[11]} | {a[13]} | {(matching.Verified == true ? "✔" : "✘")} | {a[14]} | {F((double?)a[19])} | {F((double?)a[20])} | {F((double?)a[21])} | {F((double?)a[25])} | {ratio} | {(matching.Reason ?? "").Replace("|", "/").Replace("\n", " ")} |");
                }
                sb.AppendLine();
            }
            if (figures.Count > 0) { sb.AppendLine("## 그래프\n"); foreach (var f in figures) sb.AppendLine($"- [{f}](figures/{f}) — 원본은 summary.csv / samples.csv"); sb.AppendLine(); }
            sb.AppendLine("## 한계와 재현\n");
            sb.AppendLine("- 관리 할당량: " + (selected.Any(a => a.AllocationSupported) ? "지원되는 표본만 AllocationBytes에 기록" : "이 환경에서는 스레드 할당 카운터가 지원되지 않아 null(빈 값)로 기록") + ". GC 횟수는 측정 구간 전후 `GC.CollectionCount` 차이.");
            sb.AppendLine("- 기준 대비: A는 SQLiteNative/Relational, B/C는 Collection(C# 기준)이 같은 Run·같은 조건에 유효하게 있을 때만 계산한다.");
            sb.AppendLine("- Phase 3.7(133/144 발행·재개방) 미완료 11개와 S100K 메모리 증적, S10K/S100K 및 전체 매트릭스 측정은 이번 Run에 포함하지 않았다.");
            if (extra != null && extra.Count > 0) sb.AppendLine("\n```json\n" + extra.ToString(Formatting.Indented) + "\n```");
            return sb.ToString();
        }

        static bool IsBaseline(string study, PlanRow r) => study == "A" ? r.Engine == "SQLiteNative" && r.Shape == "Relational" : r.Engine == "Collection";
    }
}
