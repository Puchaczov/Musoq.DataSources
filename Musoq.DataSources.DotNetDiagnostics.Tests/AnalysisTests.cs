using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed partial class AnalysisTests
{
    [TestMethod]
    public void QualityDistinguishesMissingStacksAndMissingProviders()
    {
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            db.Add("traces", new TraceRow("a", DateTime.UnixEpoch, 50, 1, true));
            db.Add("threadSamples", new SampleRow("a", 1, 2, 10, null, null, null));
            db.Add("threadSamples", new SampleRow("a", 1, 2, 11, 1, null, null));
            db.Add("stackFrames", new FrameRow("a", 1, 0, 0, "m", "f", "0"));
        });
        var rows = Fixture.Query($"select Measurement, Status, CoveragePercent, EventsLost from dotnet.captureQuality(r'{path}')");
        CollectionAssert.AreEqual(new object[] { "threadSamples", "Incomplete", 50d, 1 },
            rows.Single(r => (string)r[0] == "threadSamples"));
        Assert.AreEqual("NoObservations", rows.Single(r => (string)r[0] == "cpuSamples")[1]);
        Assert.AreEqual("NotSelected", rows.Single(r => (string)r[0] == "eventPayloads")[1]);
        Assert.IsTrue(Fixture.Query($"select Measurement from dotnet.measurements(r'{path}')").Length > 0);
    }
}
