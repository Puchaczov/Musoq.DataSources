using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class CorrelationTests
{
    private const string Runtime = "Microsoft-Windows-DotNETRuntime";

    [DataTestMethod]
    [DataRow("App", "Work", "activities", 1, 1)]
    [DataRow("App", "Work", "activities", 2, 4)]
    [DataRow("App", "Child", "activities", 3, 5)]
    [DataRow(Runtime, "Contention", "contentions", 1, 1)]
    [DataRow(Runtime, "WaitHandleWait", "waits", 2, 2)]
    public void Matched(string provider, string op, string table, int start, int stop)
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("trace", db);
        var parent = Guid.NewGuid();
        c.Correlate(provider, op + "/Start", 1, start, 10, "a", parent, 4);
        c.Correlate(provider, op + "/Stop", 1, stop, 10 + stop - start, "a");
        c.Complete();
        var row = db.Rows<SpanRow>(Relation.Find(table)).Single();
        Assert.AreEqual(start == stop ? (int?)start : null, row.ThreadId);
        Assert.AreEqual(parent.ToString(), row.ParentActivityId);
        Assert.AreEqual(4, row.StackId);
        Assert.AreEqual((long)stop - start, row.DurationUs);
        Assert.AreEqual(0L, db.Counts()["diagnostics"]);
    }

    [DataTestMethod]
    [DataRow("App", "Contention/Start", "activities")]
    [DataRow("App", "WaitHandleWait/Start", "activities")]
    [DataRow("App", "Work/Stop", "activities")]
    [DataRow(Runtime, "Contention/Start", "contentions")]
    [DataRow(Runtime, "WaitHandleWait/Stop", "waits")]
    public void Orphans(string provider, string name, string expected)
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("trace", db);
        c.Correlate(provider, name, 1, 1, 0, "a");
        c.Complete();
        Assert.AreEqual(
            expected,
            db.Rows<DiagnosticRow>(Relation.Find("diagnostics")).Single().Relation
        );
    }

    [DataTestMethod]
    [DataRow("App", "X", 2, "a")]
    [DataRow("Other", "X", 1, "a")]
    [DataRow("App", "Y", 1, "a")]
    [DataRow("App", "X", 1, "b")]
    public void Independent(string provider, string operation, int pid, string activity)
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("t", db);
        c.Correlate("App", "X/Start", 1, 1, 5, "a");
        c.Correlate(provider, operation + "/Start", pid, 2, 10, activity);
        c.Correlate("App", "X/Stop", 1, 1, 11, "a");
        c.Correlate(provider, operation + "/Stop", pid, 2, 17, activity);
        CollectionAssert.AreEqual(
            new long[] { 6, 7 },
            db.Rows<SpanRow>(Relation.Find("activities"))
                .Select(x => x.DurationUs)
                .Order()
                .ToArray()
        );
    }

    [DataTestMethod]
    [DataRow("System.Threading.Tasks.TplEventSource", "X/Start", "id")]
    [DataRow(Runtime, "GC/Start", "id")]
    [DataRow("Microsoft-Windows-DotNETRuntimeRundown", "X/Stop", "id")]
    [DataRow("App", "Work/Start", null)]
    [DataRow("App", "Work/Info", "id")]
    public void IgnoreNonActivities(string provider, string name, string? activity)
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("t", db);
        c.Correlate(provider, name, 1, 1, 10, activity);
        c.Complete();
        Assert.IsTrue(db.Counts().Values.All(x => x == 0));
    }

    [TestMethod]
    public void NestedSpansUseMostRecentStart()
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("t", db);
        foreach (var n in new[] { 1, 2, 3, 4 })
            c.Correlate("App", n <= 2 ? "X/Start" : "X/Stop", 1, 1, n, "a");
        CollectionAssert.AreEqual(
            new long[] { 1, 3 },
            db.Rows<SpanRow>(Relation.Find("activities"))
                .Select(x => x.DurationUs)
                .Order()
                .ToArray()
        );
    }

    [TestMethod]
    public void ReversedClockDoesNotProduceNegativeLatency()
    {
        using var db = Store.Temporary(default);
        var c = new Concurrency("t", db);
        c.Correlate("App", "X/Start", 1, 1, 10, "a");
        c.Correlate("App", "X/Stop", 1, 1, 2, "a");
        c.Complete();
        Assert.AreEqual(0L, db.Counts()["activities"]);
        Assert.AreEqual(1L, db.Counts()["diagnostics"]);
    }

    [DataTestMethod]
    [DataRow(0.001, 1L)]
    [DataRow(1.125, 1125L)]
    [DataRow(0.0004, 0L)]
    public void ConvertsMilliseconds(double ms, long us) => Assert.AreEqual(us, TraceReader.Us(ms));
}
