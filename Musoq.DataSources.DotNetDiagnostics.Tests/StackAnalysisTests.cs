using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
    [TestMethod]
    public void RecursionCountsOnceButTreeRetainsDepthAndMissingSamples()
    {
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            for (int i = 0; i < 4; i++)
                db.Add("stackFrames", new FrameRow("t", 2, i, 1, "M", i == 3 ? "Root" : "F", "0"));
            db.Add("threadSamples", new SampleRow("t", 1, 1, 10, 2, null, null));
            db.Add("threadSamples", new SampleRow("t", 1, 1, 20, null, null, null));
            db.Add("cpuSamples", new SampleRow("t", 1, 1, 10, 2, null, null));
            db.Add("threadSamples", new SampleRow("t", 2, 1, 10, 2, null, null));
        });
        var rows = Fixture.Query($"select ExclusivePercent, InclusiveSamples from dotnet.hotspots(r'{path}') " +
            "where MethodName='F' and Measurement='threadSamples' and ProcessId=1");
        CollectionAssert.AreEqual(new object[] { 50d, 1L }, rows.Single());
        rows = Fixture.Query($"select Samples from dotnet.callers(r'{path}', 'F') where Caller='F'");
        Assert.AreEqual(3, rows.Length);
        Assert.IsTrue(rows.All(r => (long)r[0] == 1));
        Assert.AreEqual(3, Fixture.Query($"select Samples from dotnet.callees(r'{path}', 'Root')").Length);
        Assert.AreEqual(13, Fixture.Query($"select NodeId from dotnet.callTree(r'{path}')").Length);
        Assert.AreEqual(4, Fixture.Query($"select Path from dotnet.foldedStacks(r'{path}')").Length);
        Assert.AreEqual(1, Fixture.Query($"select TotalSamples from dotnet.hotspots(r'{path}', 1, 20, 21)").Length);
    }
}
