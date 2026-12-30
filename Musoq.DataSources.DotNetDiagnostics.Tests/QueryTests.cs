using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public class QueryTests
{
    [TestMethod]
    public void MetadataDoesNotOpenFiles()
    {
        var schema = new DotNetSchema();
        foreach (var r in Relation.All)
            Assert.AreEqual(
                r.Row,
                schema.GetTableByName(r.Name, null!, "missing").Metadata.TableEntityType
            );
    }

    [TestMethod]
    public void InvalidPathsFailDuringMetadataAndPlanning()
    {
        var schema = new DotNetSchema();
        foreach (var relation in Relation.All)
        {
            Assert.ThrowsException<ArgumentException>(() =>
                schema.GetTableByName(relation.Name, null!, "bad\0path")
            );
            Assert.ThrowsException<ArgumentException>(() =>
                schema.TryPlanSource(relation.Name, null!, "bad\0path")
            );
        }
    }

    [TestMethod]
    public void PackagedXmlMatchesEveryRuntimeRelation()
    {
        var path = Path.ChangeExtension(typeof(DotNetSchema).Assembly.Location, ".xml");
        var constructors = System
            .Xml.Linq.XDocument.Load(path)
            .Descendants("virtual-constructor")
            .ToArray();
        Assert.AreEqual(new DotNetSchema().GetConstructors().Length, constructors.Length);
        foreach (var r in AnalysisCatalog.All)
        {
            var item = constructors.First(c =>
                c.Descendants("from").Single().Value.StartsWith("dotnet." + r.Name + "(")
            );
            var columns = item.Descendants("column").ToArray();
            var input = item.Descendants("virtual-param").First();
            Assert.AreEqual("path", (string?)input.Attribute("kind"));
            Assert.AreEqual("invocation-directory", (string?)input.Attribute("relative-to"));
            foreach (var (field, node) in r.Fields.Zip(columns))
            {
                var type = Nullable.GetUnderlyingType(field.PropertyType) ?? field.PropertyType;
                var nullable =
                    new System.Reflection.NullabilityInfoContext().Create(field).ReadState
                    == System.Reflection.NullabilityState.Nullable;
                var label = type.Name switch
                {
                    "Int32" => "int",
                    "Int64" => "long",
                    "Boolean" => "bool",
                    "String" => "string",
                    "Double" => "double",
                    _ => type.Name,
                };
                Assert.AreEqual(
                    label + (nullable ? "?" : ""),
                    (string?)node.Attribute("type"),
                    field.Name
                );
                Assert.AreEqual(nullable, (bool)node.Attribute("nullable")!);
                Assert.AreNotEqual(field.Name, node.Value.Replace(" ", ""));
            }
            CollectionAssert.AreEqual(
                r.Fields.Select(f => f.Name).ToArray(),
                columns.Select(c => c.Attribute("name")!.Value).ToArray()
            );
            Assert.IsTrue(item.Descendants("description").Single().Value.Length > 0);
        }
    }

    [TestMethod]
    public void CompiledQueriesReadControlledCaptures()
    {
        var folder = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (folder == null)
            Assert.Inconclusive("Set MUSOQ_TEST_CAPTURE to the controlled fixture directory.");
        if (Environment.GetEnvironmentVariable("MUSOQ_TEST_HEAP") is string heap)
        {
            using var graph = Store.Read(heap, default);
            using var types = Store.Read(heap, default, target: Relation.Find("types"));
            Assert.AreEqual(graph.Counts()["types"], types.Counts()["types"]);
            Assert.AreEqual(0L, types.Counts()["references"]);
            Assert.AreEqual(0L, types.Counts()["dominators"]);
            var shared = graph
                .Rows<ObjectRow>(Relation.Find("objects"))
                .Single(o => o.TypeName == "SharedPayload");
            var owner = graph
                .Rows<ObjectRow>(Relation.Find("objects"))
                .Single(o => o.TypeName == "Both");
            Assert.AreEqual(
                owner.Address,
                graph
                    .Rows<DominatorRow>(Relation.Find("dominators"))
                    .Single(d => d.Address == shared.Address)
                    .ImmediateDominator
            );
        }
        var trace = Path.Combine(folder, "test.nettrace");
        var b33 = Path.Combine(folder, "b33.midx");
        var candidate = Path.Combine(folder, "slow.midx");
        var baseline = Path.Combine(folder, "baseline.midx");
        foreach (var input in new[] { trace, b33, candidate, baseline })
            Assert.IsTrue(File.Exists(input), Path.GetFileName(input));
        Assert.IsTrue(RecipeTests.Run("musoq-stacks", b33, b33, b33) > 0);
        Assert.IsTrue(RecipeTests.Run("allocation-sites", b33, b33, b33) > 0);
        Assert.IsTrue(RecipeTests.Run("compare", candidate, baseline, b33) > 0);
        using (var metadata = Store.Read(trace, default, target: Relation.Find("traces")))
        {
            Assert.AreEqual(1L, metadata.Counts()["traces"]);
            Assert.AreEqual(0L, metadata.Counts()["events"]);
            Assert.AreEqual(0L, metadata.Counts()["stackFrames"]);
        }
        var original = Path.Combine(folder, "b33.nettrace");
        const string phasesSql =
            "select OperationName, StartUs, EndUs from #dotnet.activities('{0}') "
            + "where ProviderName = 'Diagnostics-Workload' order by StartUs";
        string[] Phases(string path)
        {
            using var query = InstanceCreatorHelpers.CompileForExecution(
                string.Format(phasesSql, path.Replace("'", "''")),
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            );
            var rows = query.Run().ToList();
            return Enumerable
                .Range(0, rows.Count)
                .Select(i => string.Join("|", rows[i].ReadValues()))
                .ToArray();
        }
        CollectionAssert.AreEqual(Phases(original), Phases(b33));
        using (var benchmark = Store.Read(b33, default))
        {
            int expected = Environment.GetEnvironmentVariable("MUSOQ_LAB_SUITE") == "Full" ? 5 : 1;
            var phases = benchmark
                .Rows<SpanRow>(Relation.Find("activities"))
                .Where(a => a.ProviderName == "Diagnostics-Workload")
                .OrderBy(a => a.StartUs)
                .ToArray();
            Assert.AreEqual(2 * expected, phases.Length);
            for (int i = 0; i < phases.Length; i += 2)
            {
                Assert.AreEqual("Compile", phases[i].OperationName);
                Assert.AreEqual("Execute", phases[i + 1].OperationName);
                Assert.IsTrue(phases[i].EndUs <= phases[i + 1].StartUs);
            }
        }
        using (
            var db = Store.Read(
                trace,
                default,
                new Selection("Diagnostics-Workload", "Operation/Start", "iteration")
            )
        )
        {
            var spans = db.Rows<SpanRow>(Relation.Find("activities"))
                .Where(s => s.ProviderName == "Diagnostics-Workload")
                .ToArray();
            Assert.IsTrue(spans.Any(s => s.StartThreadId != s.EndThreadId && s.ThreadId == null));
            Assert.IsTrue(
                db.Rows<SpanRow>(Relation.Find("contentions")).Any(s => s.DurationUs > 0)
            );
            Assert.IsTrue(
                db.Rows<ExceptionRow>(Relation.Find("exceptions"))
                    .Any(s => s.ExceptionType.Contains("InvalidOperationException"))
            );
            var pauses = db.Rows<PauseRow>(Relation.Find("gcPauses")).ToArray();
            Assert.IsTrue(pauses.Any(p => p.DurationUs > 0 && p.Generation == 2));
            Assert.IsTrue(pauses.All(p => p.Reason != "SuspendOther"));
            Assert.IsTrue(db.Rows<CounterRow>(Relation.Find("counters")).Any(c => c.Mean.HasValue));
            Assert.IsTrue(
                db.Rows<HeapStatsRow>(Relation.Find("gcHeapStats")).Any(h => h.TotalHeapSize > 0)
            );
            var frames = db.Rows<FrameRow>(Relation.Find("stackFrames")).ToArray();
            Assert.IsTrue(frames.Any(f => f.MethodName?.Contains("HotLoop") == true));
            Assert.AreEqual(
                frames.Length,
                db.Rows<StackRow>(Relation.Find("stacks")).Sum(s => s.FrameCount)
            );
            Assert.IsTrue(db.Rows<JitRow>(Relation.Find("jit")).Any(j => j.DurationUs > 0));
            Assert.IsFalse(db.Rows<SampleRow>(Relation.Find("cpuSamples")).Any());
            var fields = db.Rows<PayloadRow>(Relation.Find("eventPayloads")).ToArray();
            Assert.IsTrue(fields.Length > 0);
            Assert.AreEqual("0", fields[0].FieldValue);
            Assert.AreEqual(
                db.Rows<EventRow>(Relation.Find("events")).LongCount(),
                db.Rows<ProviderRow>(Relation.Find("providers")).Sum(p => p.EventCount)
            );
        }
        using (
            var missing = Store.Read(trace, default, new Selection("Absent", "Absent", "Absent"))
        )
        {
            Assert.IsFalse(missing.Rows<PayloadRow>(Relation.Find("eventPayloads")).Any());
            Assert.IsTrue(
                missing
                    .Rows<DiagnosticRow>(Relation.Find("diagnostics"))
                    .Any(d => d.Relation == "eventPayloads")
            );
        }
        var index = Path.Combine(folder, Guid.NewGuid() + ".midx");
        try
        {
            Store.Index(trace, index, false, null, default);
            using var raw = Store.Read(trace, default);
            using var indexed = Store.Read(index, default);
            Assert.AreEqual(raw.Fingerprint, indexed.Fingerprint);
            Assert.AreEqual(0L, indexed.Counts()["eventPayloads"]);
            var tasks = indexed.Rows<TaskRow>(Relation.Find("tasks")).ToArray();
            Assert.IsTrue(tasks.Any(t => t.EventName.Contains("Scheduled")));
            Assert.IsTrue(
                tasks.Any(t => t.EventName.Contains("Completed") || t.EventName.EndsWith("/Stop"))
            );
            foreach (var r in Relation.All)
                CollectionAssert.AreEqual(
                    raw.Rows<object>(r).ToArray(),
                    indexed.Rows<object>(r).ToArray(),
                    r.Name
                );
        }
        finally
        {
            File.Delete(index);
        }
        var gcSql =
            $"select OverlapDuration(p.StartUs,p.EndUs,g.StartUs,g.EndUs) as SharedUs "
            + $"from #dotnet.gcPauses(r'{trace}') p inner join #dotnet.gcCollections(r'{trace}') g "
            + "on p.ProcessId = g.ProcessId and p.RuntimeId = g.RuntimeId and p.CollectionId = g.CollectionId "
            + "and (p.StartUs,p.EndUs) overlaps (g.StartUs,g.EndUs) where g.DurationUs > 0 take 1";
        using (
            var gc = InstanceCreatorHelpers.CompileForExecution(
                gcSql,
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            )
        )
            Assert.IsTrue(Convert.ToInt64(gc.Run().First().ReadValue(0)) > 0);
        var payloadSql =
            $"select FieldValue from #dotnet.eventPayloads(r'{trace}', 'Diagnostics-Workload', 'Operation/Start', 'iteration') take 1";
        using (
            var payload = InstanceCreatorHelpers.CompileForExecution(
                payloadSql,
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            )
        )
            Assert.AreEqual("0", payload.Run().First().ReadValue(0));
        foreach (
            var name in new[]
            {
                "traces",
                "processes",
                "threads",
                "providers",
                "events",
                "eventTypes",
                "threadSamples",
                "allocations",
                "gcCollections",
                "activities",
                "contentions",
                "exceptions",
                "waits",
                "threadPool",
                "tasks",
            }
        )
        {
            var path = Path.Combine(folder, "test.nettrace");
            var sql = $"select * from #dotnet.{name}(r'{path}') take 1";
            using var query = InstanceCreatorHelpers.CompileForExecution(
                sql,
                Guid.NewGuid().ToString(),
                new DotNetSchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()
            );
            Assert.AreEqual(1, query.Run().Count(), name);
        }
    }
}
