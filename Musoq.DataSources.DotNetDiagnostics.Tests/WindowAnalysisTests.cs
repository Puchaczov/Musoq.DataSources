using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
    [TestMethod]
    public void CrossThreadMarkersAndBlockingAreScopedByProcess()
    {
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            foreach (var table in new[] { "activities", "contentions", "waits" })
                db.Add(table, new SpanRow("t", 7, null, 2, 4, "P", "Work", "id", null, null, 10, 40, 30));
            for (int i = 0; i < 3; i++)
            {
                var name = i == 1 ? "Work/Stop" : "Work/Start";
                db.Add("events", new EventRow("t", i, 7, i, 10 * i, 0, "P", name, i, null, null, null));
                db.Add("eventPayloads", new PayloadRow("t", i, "P", name, "Key", "k"));
            }
        });
        var args = $"r'{path}', 7, 20, 30";
        var rows = Fixture.Query($"select DurationUs, Status from dotnet.markerWindows(r'{path}', 'P', 'Work', 'Key')");
        Assert.AreEqual(2, rows.Length);
        Assert.AreEqual(10L, rows.Single(r => (string)r[1] == "Complete")[0]);
        Assert.IsNull(rows.Single(r => (string)r[1] == "Incomplete")[0]);
        Assert.AreEqual("Clipped", Fixture.Query($"select Status from dotnet.executionWindows({args})").Single()[0]);
        foreach (var table in new[] { "waitSummary", "contentionHotspots" })
            Assert.AreEqual(10L, Fixture.Query($"select TotalUs from dotnet.{table}({args})").Single()[0]);
        Assert.AreEqual(2, Fixture.Query($"select ThreadId from dotnet.threadSummary({args})").Length);
        Assert.AreEqual(2, Fixture.Query($"select StartUs from dotnet.timeline(r'{path}', 10)").Length);
    }
}
