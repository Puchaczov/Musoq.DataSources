using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.DataSources.Tests.Common;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class ScopedRecipeTests
{
    internal static object?[][] Run(string recipe, string path, string trace = "t",
        int pid = 1, long start = 10, long end = 20, string activity = "a")
    {
        var sql = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recipes", recipe + ".sql"))
            .Replace("$capture", $"r'{path}'").Replace("$trace", $"'{trace}'")
            .Replace("$pid", pid.ToString()).Replace("$startUs", start + "l").Replace("$endUs", end + "l")
            .Replace("$activity", $"'{activity}'").Replace("$provider", "'App'")
            .Replace("$eventName", "'Run/Stop'").Replace("$field", "'id'").Replace("$execution", "'42'");
        using var compiled = InstanceCreatorHelpers.CompileForExecution(sql,
            Guid.NewGuid().ToString(), new DotNetSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
        return compiled.Run().Select(r => r.ReadValues().ToArray()).ToArray();
    }

    [TestMethod]
    public void ProfilePreservesReachableFramesAndScopedReports()
    {
        var folder = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (folder == null)
            Assert.Inconclusive("Requires controlled Docker capture.");
        using var fixture = new Fixture();
        var profile = fixture.FilePath("profile.midx");
        var full = Path.Combine(folder, "baseline.midx");
        Store.IndexSelected(Path.Combine(folder, "test.nettrace"), profile, false, [], default, true);
        using var a = Store.Read(full, default);
        using var b = Store.Read(profile, default);
        Assert.IsTrue(b.Profile);
        Assert.AreEqual("NotIndexed", b.QualityRows().Single(q => q.Measurement == "jit").Status);
        Assert.IsNull(b.QualityRows().Single(q => q.Measurement == "cpuSamples").Observations);
        using (var raw = Store.Read(Path.Combine(folder, "test.nettrace"), default))
        {
            var expected = raw.Hotspots(default).ToArray();
            Assert.IsTrue(expected.Length > 0);
            CollectionAssert.AreEquivalent(expected, a.Hotspots(default).ToArray());
            CollectionAssert.AreEquivalent(expected, b.Hotspots(default).ToArray());
            CollectionAssert.AreEquivalent(raw.AllocationReport(default, true).ToArray(),
                a.AllocationReport(default, true).ToArray());
            CollectionAssert.AreEquivalent(raw.Compilations(default, true).ToArray(),
                a.Compilations(default, true).ToArray());
        }
        Assert.IsTrue(b.Bytes < a.Bytes);
        Assert.IsFalse(b.Counts().ContainsKey("events"));
        Assert.ThrowsException<Musoq.Runtime.Exceptions.QueryExecutionException>(() =>
            Fixture.Query($"select e.EventName from dotnet.events(r'{profile}') e"));
        foreach (var relation in new[] { "threadSamples", "allocations", "activities", "gcPauses" })
        {
            var left = Fixture.Query($"select * from dotnet.{relation}(r'{full}') s");
            var right = Fixture.Query($"select * from dotnet.{relation}(r'{profile}') s");
            CollectionAssert.AreEquivalent(left.Select(r => System.Text.Json.JsonSerializer.Serialize(r)).ToArray(),
                right.Select(r => System.Text.Json.JsonSerializer.Serialize(r)).ToArray());
        }
        var ids = new[] { "threadSamples", "allocations", "activities" }
            .SelectMany(a.StackIds).ToHashSet();
        CollectionAssert.AreEquivalent(
            a.Rows<FrameRow>(Relation.Find("stackFrames")).Where(f => ids.Contains(f.StackId)).ToArray(),
            b.Rows<FrameRow>(Relation.Find("stackFrames")).ToArray());
        var request = a.Rows<SpanRow>(Relation.Find("activities")).First(s => s.OperationName == "Request");
        foreach (var name in new[] { "activity-windows", "window-leaves", "window-inclusive",
            "window-allocations", "window-pauses" })
        {
            string[] Report(string path) => Run(name, path, request.TraceId, request.ProcessId,
                request.StartUs, request.EndUs, request.ActivityId!).Select(r =>
                    System.Text.Json.JsonSerializer.Serialize(r)).ToArray();
            CollectionAssert.AreEquivalent(Report(full), Report(profile), name);
        }
    }

    [TestMethod]
    public void ScopedRecipesAgreeWithRealTraceWindows()
    {
        var folder = Environment.GetEnvironmentVariable("MUSOQ_TEST_CAPTURE");
        if (folder == null)
            Assert.Inconclusive("Requires controlled Docker capture.");
        var path = Path.Combine(folder, "baseline.midx");
        using var db = Store.Read(path, default);
        var requests = db.Rows<SpanRow>(Relation.Find("activities"))
            .Where(s => s.ProviderName == "Diagnostics-Workload" && s.OperationName == "Request")
            .ToArray();
        Assert.AreEqual(2, requests.Length);
        Assert.AreNotEqual(requests[0].ActivityId, requests[1].ActivityId);
        Assert.IsTrue(requests.Max(r => r.StartUs) < requests.Min(r => r.EndUs));
        var span = db.Rows<SpanRow>(Relation.Find("activities"))
            .Where(s => s.ProviderName == "Diagnostics-Workload" && s.ActivityId != null)
            .MaxBy(s => s.DurationUs)!;
        var samples = db.Rows<SampleRow>(Relation.Find("threadSamples")).Count(s =>
            s.ProcessId == span.ProcessId && s.TimestampUs >= span.StartUs && s.TimestampUs < span.EndUs);
        object?[][] Report(string name) =>
            Run(name, path, span.TraceId, span.ProcessId, span.StartUs, span.EndUs, span.ActivityId!);
        Assert.IsTrue(Report("activity-windows").Length > 0);
        Assert.AreEqual((long)samples, Report("window-leaves").Sum(r => Convert.ToInt64(r[^1])));
        Assert.IsTrue(Report("window-inclusive").Sum(r => Convert.ToInt64(r[^1])) >= samples);
        Assert.IsTrue(Report("window-pauses").All(r => Convert.ToInt64(r[^1]) > 0));
        Assert.AreEqual(db.Rows<AllocationRow>(Relation.Find("allocations")).LongCount(a =>
            a.ProcessId == span.ProcessId && a.TimestampUs >= span.StartUs && a.TimestampUs < span.EndUs),
            Report("window-allocations").Sum(r => Convert.ToInt64(r[3])));
    }

    [TestMethod]
    public void ScopedRecipesKeepMultiplicityAndHalfOpenWindows()
    {
        using var fixture = new Fixture();
        var path = fixture.Index(db =>
        {
            var correlation = new Concurrency("t", db);
            correlation.Correlate("App", "Run/Start", 1, 1, 10, "a");
            correlation.Correlate("App", "Run/Start", 1, 2, 15, "b");
            correlation.Correlate("App", "Run/Stop", 1, 3, 20, "a");
            correlation.Correlate("App", "Run/Stop", 1, 4, 25, "b");
            correlation.Correlate("App", "Run/Start", 1, 2, 30, "open");
            correlation.Complete();
            db.Add("activities", new SpanRow("t",1,1,1,1,"App","Compile","c","a",1,10,12,2));
            db.Add("events", new EventRow("t",1,1,1,20,20,"App","Run/Stop",2,null,null,null));
            db.Add("eventPayloads", new PayloadRow("t",1,"App","Run/Stop","id","42"));
            foreach (var time in new[] { 9, 10, 10, 15, 20 })
                db.Add("threadSamples", new SampleRow("t",1,1,time,1,null,null));
            db.Add("threadSamples", new SampleRow("t",1,1,16,null,null,null));
            db.Add("threadSamples", new SampleRow("t",2,1,16,1,null,null));
            for (int i = 0; i < 2; i++)
                db.Add("stackFrames", new FrameRow("t",1,i,42,"App","Loop","AB"));
            db.Add("allocations", new AllocationRow("t",1,1,10,"Item",100,1));
            db.Add("allocations", new AllocationRow("t",1,1,20,"Item",200,1));
            db.Add("gcPauses", new PauseRow("t",1,1,1,2,"GC",8,15,7));
            db.Add("gcPauses", new PauseRow("t",1,1,2,2,"GC",20,21,1));
        });
        Assert.AreEqual(2, Run("activity-windows", path).Length);
        Assert.AreEqual(1, Run("execution-markers", path).Length);
        foreach (var name in new[] { "window-leaves", "window-inclusive" })
        {
            var rows = Run(name, path);
            Assert.AreEqual(2, rows.Length);
            Assert.AreEqual("Loop", rows[0][^2]);
            Assert.AreEqual(3L, Convert.ToInt64(rows[0][^1]));
            Assert.IsNull(rows[1][^2]);
            Assert.AreEqual(1L, Convert.ToInt64(rows[1][^1]));
            Assert.AreEqual(3L, Run(name, path, start: 15, end: 25).Sum(r => Convert.ToInt64(r[^1])));
        }
        Assert.AreEqual(100L, Convert.ToInt64(Run("window-allocations", path).Single()[4]));
        Assert.AreEqual(5L, Convert.ToInt64(Run("window-pauses", path).Single()[3]));
        using var store = Store.Read(path, default);
        Assert.IsTrue(store.Rows<DiagnosticRow>(Relation.Find("diagnostics")).Any(r => r.Relation == "activities"));
    }
}
