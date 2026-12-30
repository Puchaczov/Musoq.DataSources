using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
    [TestMethod]
    public void PauseUnionAndAllocationAmountsRespectWindows()
    {
        using var files = new Fixture();
        var path = files.Index(db =>
        {
            db.Add("traces", new TraceRow("a", DateTime.UnixEpoch, 100, 0, true));
            foreach (var t in new[] { 10, 15, 20 })
            {
                db.Add("allocations", new AllocationRow("a", 1, 1, t, "T", t, 1));
                db.Evidence("allocationKindsV1", new AllocationKindEvidence(t == 15 ? "Large" : "Small"));
                db.Add("gcPauses", new PauseRow("a", 1, 1, t, 2, "GC", t, t + 10, 10));
            }
            db.Add("gcCollections", new CollectionRow("a", 1, 1, 2, 2, "GC", "test", 11, 12, 1));
        });
        var args = $"r'{path}', 1, 10, 20";
        CollectionAssert.AreEqual(new object[] { 10L, 2L, 1L, 100d, 10L },
            Fixture.Query($"select SuspensionUs, PauseCount, Gen2Collections, SuspensionPercent, P95PauseUs from dotnet.gcSummary({args})").Single());
        CollectionAssert.AreEqual(new object[] { 25L, 15L, 2500000d },
            Fixture.Query($"select SampledBytes, LargeObjectSampledBytes, SampledBytesPerSecond from dotnet.allocationSummary({args})").Single());
        CollectionAssert.AreEqual(new object[] { 25L, 100d, 1L },
            Fixture.Query($"select SampledBytes, PercentOfSampledBytes, LargeObjectTicks from dotnet.allocationHotspots({args})").Single());
    }
}
