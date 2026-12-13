using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class MemoryEventTests
{
    [DataTestMethod]
    [DataRow(0, "NonConcurrent")]
    [DataRow(1, "Foreground")]
    [DataRow(2, "Background")]
    [DataRow(2, "Blocking")]
    public void CollectionWithinSuspension(int gen, string kind)
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        m.Suspend(1, 2, 4, GCSuspendEEReason.SuspendForGC);
        m.Start(1, 2, 5, 8, gen, "Induced", kind);
        m.Restart(1, 2, 6);
        m.Stop(1, 2, 10, 8);
        m.Complete();
        Assert.AreEqual(
            new CollectionRow("t", 1, 2, 8, gen, "Induced", kind, 5, 10, 5),
            db.Rows<CollectionRow>(Relation.Find("gcCollections")).Single()
        );
        var pause = db.Rows<PauseRow>(Relation.Find("gcPauses")).Single();
        Assert.AreEqual(8, pause.CollectionId);
        Assert.AreEqual(gen, pause.Generation);
        Assert.AreEqual(2L, pause.DurationUs);
        Assert.AreEqual(0L, db.Counts()["diagnostics"]);
    }

    [DataTestMethod]
    [DataRow(2, 1, 1)]
    [DataRow(1, 2, 1)]
    [DataRow(1, 1, 2)]
    public void OverlappingCollections(int pid, int runtime, int count)
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        m.Start(1, 1, 0, 1, 2, "A", "Background");
        m.Start(pid, runtime, 1, count, 0, "B", "Foreground");
        m.Stop(pid, runtime, 2, count);
        m.Stop(1, 1, 9, 1);
        var rows = db.Rows<CollectionRow>(Relation.Find("gcCollections"))
            .ToDictionary(x => x.Reason);
        Assert.AreEqual(9L, rows["A"].DurationUs);
        Assert.AreEqual(1L, rows["B"].DurationUs);
    }

    [DataTestMethod]
    [DataRow("missing stop")]
    [DataRow("missing start")]
    [DataRow("reversed")]
    [DataRow("duplicate start")]
    public void ExcludesUnreliableCollections(string error)
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        if (error != "missing start")
            m.Start(1, 2, 10, 3, 2, "GC", "Background");
        if (error == "duplicate start")
            m.Start(1, 2, 11, 3, 2, "GC", "Background");
        if (error != "missing stop")
            m.Stop(1, 2, error == "reversed" ? 9 : 15, 3);
        m.Complete();
        Assert.AreEqual(0L, db.Counts()["gcCollections"]);
        Assert.IsTrue(
            db.Rows<DiagnosticRow>(Relation.Find("diagnostics"))
                .Any(r => r.Relation == "gcCollections")
        );
    }

    [DataTestMethod]
    [DataRow("reversed")]
    [DataRow("duplicate")]
    [DataRow("unfinished")]
    public void InvalidSuspension(string error)
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        m.Suspend(1, 2, 10, GCSuspendEEReason.SuspendForGCPrep);
        if (error == "duplicate")
            m.Suspend(1, 2, 11, GCSuspendEEReason.SuspendForGC);
        if (error != "unfinished")
            m.Restart(1, 2, error == "reversed" ? 8 : 20);
        m.Complete();
        Assert.AreEqual(0L, db.Counts()["gcPauses"]);
        Assert.AreEqual(1L, db.Counts()["diagnostics"]);
    }

    [TestMethod]
    public void IgnoreNonGc()
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        m.Suspend(1, 2, 1, (GCSuspendEEReason)0);
        m.Restart(1, 2, 5);
        m.Complete();
        Assert.IsTrue(db.Counts().Values.All(x => x == 0));
    }

    [TestMethod]
    public void EarlierCollectionDoesNotOwnPause()
    {
        using var db = Store.Temporary(default);
        var m = new MemoryEvents("t", db);
        m.Start(1, 2, 0, 1, 2, "A", "Background");
        m.Suspend(1, 2, 10, GCSuspendEEReason.SuspendForGC);
        m.Restart(1, 2, 11);
        Assert.IsNull(db.Rows<PauseRow>(Relation.Find("gcPauses")).Single().CollectionId);
    }

    [DataTestMethod]
    [DataRow(0L, 42L, 42L)]
    [DataRow(-1L, 20L, 20L)]
    [DataRow(6000000000L, 20L, 6000000000L)]
    public void AllocationWidth(long wide, long fallback, long expected) =>
        Assert.AreEqual(expected, MemoryEvents.Amount(wide, fallback));

    [DataTestMethod]
    [DataRow(3, 3d)]
    [DataRow(4L, 4d)]
    [DataRow(1.5, 1.5)]
    [DataRow(1.25f, 1.25)]
    [DataRow("bad", null)]
    public void CounterNumbers(object value, double? expected)
    {
        using var db = Store.Temporary(default);
        new MemoryEvents("t", db).Counter(
            1,
            2,
            "runtime",
            "rate",
            new Dictionary<string, object>
            {
                { "Mean", value },
                { "Increment", 1 },
                { "DisplayUnits", "bytes" },
            }
        );
        Assert.AreEqual(
            new CounterRow("t", 1, 2, "runtime", "rate", expected, 1, null, "bytes"),
            db.Rows<CounterRow>(Relation.Find("counters")).Single()
        );
    }
}
