using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
    [TestMethod]
    public void MultipleProcessesRequireAnExplicitScope()
    {
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            db.Add("stackFrames", new FrameRow("t", 1, 0, 1, "M", "F", "1"));
            foreach (var pid in new[] { 1, 2 })
                db.Add("threadSamples", new SampleRow("t", pid, 1, 0, 1, null, null));
        });
        var result = Fixture.Query($"select Change, Delta from dotnet.compareHotspots(r'{path}',r'{path}')").Single();
        Assert.AreEqual("Ambiguous", result[0]);
        Assert.IsNull(result[1]);
    }

    [TestMethod]
    public void ComparisonUsesProcessLocalDenominatorsAndPreservesUnmatchedMethods()
    {
        using var files = new Fixture();
        string Build(int pid, int count) => files.Index(db =>
        {
            db.Add("traces", new TraceRow("t", DateTime.UnixEpoch, count * 100, 0, true));
            db.Add("stackFrames", new FrameRow("t", 1, 0, pid, "M", "F", "0"));
            db.Add("stackFrames", new FrameRow("t", 2, 0, 9, "M", "G" + pid, "1"));
            for (int i = 0; i < count; i++)
                db.Add("threadSamples", new SampleRow("t", pid, 1, i, i == 0 ? 2 : 1, null, null));
            db.Add("allocations", new AllocationRow("t", pid, 1, 1, "T", count, 1));
            db.Add("gcPauses", new PauseRow("t", pid, 1, 1, 0, "GC", 0, count, count));
            db.Add("jit", new JitRow("t", pid, 1, 1, "M", "F", 0, count, count));
            foreach (var table in new[] { "contentions", "activities" })
                db.Add(table, new SpanRow("t", pid, 1, 1, 1, "P", "Work", null, null, 1, 0, count, count));
        }, $"{pid}.midx");
        var paths = $"r'{Build(10, 2)}', r'{Build(20, 4)}'";
        var rows = Fixture.Query($"select Change, DeltaPercentagePoints from dotnet.compareHotspots({paths})");
        CollectionAssert.AreEquivalent(new[] { "Added", "Removed", "Matched" }, rows.Select(r => (string)r[0]).ToArray());
        Assert.AreEqual(25d, rows.Single(r => (string)r[0] == "Matched")[1]);
        Assert.AreEqual(0d, Fixture.Query($"select DeltaPercentagePoints from dotnet.compareHotspots({paths},10,0,2,20,0,2) where Change='Matched'").Single()[0]);
        Assert.IsTrue(Fixture.Query($"select Measurement from dotnet.comparisonQuality({paths})").Length > 0);
        foreach (var suffix in new[] { "Allocations", "Gc", "Jit", "Contention", "Activities" })
            Assert.AreEqual(2d, Fixture.Query($"select Delta from dotnet.compare{suffix}({paths})").Single()[0]);
    }
}
