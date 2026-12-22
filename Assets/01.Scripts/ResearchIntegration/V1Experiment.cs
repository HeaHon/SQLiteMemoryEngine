using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SQLiteMemoryEngine.ResearchC;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using System.Collections.Generic;

namespace SQLiteMemoryEngine.ResearchIntegration
{
    public static class V1Experiment
    {
        static BulkLoadContext Copy(PlanRow row, RunContext cx, AttemptResult res, string engine)
        {
            var ctx = new BulkLoadContext { StreamingAssetsRoot = cx.Data.DataRoot, Scale = (DataScale)Enum.Parse(typeof(DataScale),row.Scale), Complexity = (DataComplexity)Enum.Parse(typeof(DataComplexity),row.Complexity), Shape = (DataShape)Enum.Parse(typeof(DataShape),row.Shape) };
            string format = engine == "RocksDB" ? "RocksDB" : engine == "LiteDB" ? "LiteDB" : "SQLite";
            bool folder = engine == "RocksDB";
            string source = folder ? ctx.GetDbFolderPath(format) : ctx.GetDbFilePath(format);
            if (folder ? !Directory.Exists(source) : !File.Exists(source)) throw new FileNotFoundException(source);
            ctx.StreamingAssetsRoot = Path.Combine(cx.Data.Scratch,"v1-"+Guid.NewGuid().ToString("N"));
            string target = folder ? ctx.GetDbFolderPath(format) : ctx.GetDbFilePath(format);
            foreach (string file in folder ? Directory.GetFiles(source,"*",SearchOption.AllDirectories) : new[] { source })
            {
                string destination = folder ? Path.Combine(target,file.Substring(source.Length+1)) : target;
                string sha = GameSave.Sha256File(file); res.Evidence.Add(file+" sha256="+sha);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)); File.Copy(file,destination);
                if (GameSave.Sha256File(destination) != sha) throw new IOException("V1 copy hash mismatch");
            }
            return ctx;
        }
        static IQueryBenchmarkSession Open(BulkLoadContext ctx,string engine) => engine switch
        {
            "SQLiteNative" => new SqliteNativeQueryEngine(ctx.GetDbFilePath("SQLite")),
            "SQLiteORM" => new SqliteORMQueryEngine(ctx.GetDbFilePath("SQLite")),
            "LiteDB" => new LiteDbQueryEngine(ctx.GetDbFilePath("LiteDB")),
            "RocksDB" => new RocksDbQueryEngine(ctx.GetDbFolderPath("RocksDB")),
            _ => throw new NotSupportedException(engine)
        };
        static TargetFormat Format(string engine) => engine == "RocksDB" ? TargetFormat.RocksDB : engine == "LiteDB" ? TargetFormat.LiteDB : engine == "SQLiteORM" ? TargetFormat.SQLite_ORM : TargetFormat.SQLite_NativeC;
        // V1 containers share typed schemas within a shape/complexity. Physical row order is immaterial.
        static string LoadedHash(object data)
        {
            JToken Normalize(JToken t)
            {
                if(t is JObject o) return new JObject(o.Properties().OrderBy(p=>p.Name,StringComparer.Ordinal).Select(p=>new JProperty(p.Name,Normalize(p.Value))));
                if(t is JArray a) return new JArray(a.Select(Normalize).OrderBy(x=>x.ToString(Formatting.None),StringComparer.Ordinal));
                return t.DeepClone();
            }
            return Hashing.Sha256Text(Normalize(JToken.FromObject(data)).ToString(Formatting.None));
        }
        public static string Browse(ExperimentData data,DataScale scale,DataComplexity complexity,DataShape shape,string engine,string caseId,bool bulk)
        {
            var row = new PlanRow { Scale=scale.ToString(), Complexity=complexity.ToString(), Shape=shape.ToString(),Engine=engine,Case=bulk?"V1-Bulk":caseId,DataVersion="V1",Mode="Verify" };
            var cx = new RunContext { Data=data }; var res=new AttemptResult { Row=row };
            Run(row,cx,res); return $"{res.Status} {res.Reason}\n"+string.Join("\n",res.Metrics.Select(kv=>kv.Key+": "+kv.Value));
        }
        public static void Run(PlanRow row, RunContext cx, AttemptResult res)
        {
            res.Phase = ExpPhase.ValidatingInput; cx.OnPhase(res.Phase);
            BulkLoadContext target = null, baseline = null;
            try
            {
                target = Copy(row,cx,res,row.Engine); res.InputHash = Hashing.Sha256Text(string.Join("|",res.Evidence));
                if (row.Case == "V1-Bulk")
                {
                    var format = Format(row.Engine);
                    if (!BulkLoadRegistry.TryGetModule(target.Shape,out var registered) || !(registered is BulkLoadModuleBase module)) { res.Status=ExpStatus.Unsupported; res.Reason="V1 bulk loader unavailable"; return; }
                    baseline = Copy(row,cx,res,"SQLiteNative");
                    if (!module.TryMeasureWithData(TargetFormat.SQLite_NativeC,baseline,out var referenceMeasure,out object referenceData) || referenceData == null) { res.Status=ExpStatus.Unsupported;res.Reason="V1 reference bulk loader unavailable: "+referenceMeasure.FormatName;return; }
                    string expectedHash = LoadedHash(referenceData); res.ExpectedHash=expectedHash;
                    for(int i=-(row.Measure?row.Warmup:0);i<(row.Measure?row.Iterations:1);i++)
                    {
                        if(cx.Stop(out var why)){res.Status=why;return;}
                        if(!module.TryMeasureWithData(format,target,out var measured,out object actualData)){res.Status=ExpStatus.Unsupported;res.Reason="V1 target bulk loader unavailable";return;}
                        string hash=actualData==null?null:LoadedHash(actualData); res.FinalHash=hash;
                        bool valid=hash==expectedHash;
                        res.Metrics["RetainedBytes"]=measured.RetainedMemoryBytes; res.AllocationSupported=measured.AllocationMeasurementSupported;res.AllocationNote=measured.AllocationMeasurementNote;
                        if(row.Measure){var sample=Sample.FromTicks((long)Math.Round(measured.ExecutionTimeMs*Stopwatch.Frequency/1000),Stopwatch.Frequency,i<0?i+row.Warmup:i,i<0?"Warmup":"Measured");sample.Valid=valid;sample.FailureReason=valid?null:"V1 loaded data hash mismatch";sample.Ops=1;if(measured.AllocationMeasurementSupported)sample.AllocBytes=measured.TotalAllocatedBytes;res.Samples.Add(sample);}
                        if(!valid){res.Status=ExpStatus.Fail;res.Reason="V1 bulk result hash mismatch: "+measured.FormatName;return;}
                    }
                    res.Verified=true;res.Measured=row.Measure;res.Status=ExpStatus.Pass;return;
                }
                string sql = ResearchSandboxQueryPresets.GetCaseQuery(target.Shape,target.Scale,target.Complexity,row.Case[3]);
                var parsed = QuerySpecParser.Parse(sql);
                if (!parsed.IsSuccess) { res.Status=ExpStatus.Unsupported; res.Reason=parsed.ErrorMessage; return; }
                baseline = Copy(row,cx,res,"SQLiteNative");
                using var reference = Open(baseline,"SQLiteNative"); using var test = Open(target,row.Engine);
                var expected = reference.ExecuteForVerification(parsed.Spec); var actual = test.ExecuteForVerification(parsed.Spec);
                if (!expected.IsEquivalentTo(actual,parsed.Spec,out string diff)) { res.Status=ExpStatus.Fail; res.Reason=diff; return; }
                res.Verified=true; res.Metrics["Rows"]=actual.Rows.Count; res.Metrics["Sql"]=sql; res.Metrics["Preview"]=JsonConvert.SerializeObject(actual.Rows.Take(10));
                if (row.Measure)
                {
                    test.Prepare(parsed.Spec); int g0=GC.CollectionCount(0),g1=GC.CollectionCount(1),g2=GC.CollectionCount(2); res.AllocationSupported=AllocProbe.Supported(out string note); res.AllocationNote=note;
                    for(int i=-row.Warmup;i<row.Iterations;i++)
                    {
                        if(cx.Stop(out var why)){res.Status=why;return;}
                        var a0=AllocProbe.Read(); long t0=Stopwatch.GetTimestamp(); var value=test.ExecuteForMeasurement(parsed.Spec); long t1=Stopwatch.GetTimestamp(); var a1=AllocProbe.Read();
                        var sample=Sample.FromTicks(t1-t0,Stopwatch.Frequency,i<0?i+row.Warmup:i,i<0?"Warmup":"Measured"); sample.Rows=value.Rows.Count; sample.Ops=1; sample.Valid=expected.IsEquivalentTo(value,parsed.Spec,out diff); sample.FailureReason=diff;
                        if(a0.HasValue && a1.HasValue)sample.AllocBytes=a1-a0; res.Samples.Add(sample);
                        if(!sample.Valid){res.Status=ExpStatus.Fail;res.Reason=diff;return;}
                    }
                    res.GcGen0=GC.CollectionCount(0)-g0;res.GcGen1=GC.CollectionCount(1)-g1;res.GcGen2=GC.CollectionCount(2)-g2;res.Measured=true;
                }
                res.Status=ExpStatus.Pass;
            }
            catch(FileNotFoundException ex){res.Status=ExpStatus.Missing;res.Reason=ex.Message;}
            finally
            {
                foreach(var evidence in res.Evidence.ToArray())
                {
                    int i=evidence.LastIndexOf(" sha256=",StringComparison.Ordinal); if(i<0)continue;
                    if(!File.Exists(evidence.Substring(0,i)) || GameSave.Sha256File(evidence.Substring(0,i))!=evidence.Substring(i+8)){res.Status=ExpStatus.Fail;res.Reason="V1 original changed";}
                }
                foreach(var c in new[] {target,baseline}) if(c!=null && Directory.Exists(c.StreamingAssetsRoot)) Directory.Delete(c.StreamingAssetsRoot,true);
            }
        }
    }
}
