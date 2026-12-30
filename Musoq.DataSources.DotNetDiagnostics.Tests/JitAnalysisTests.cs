using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

public sealed partial class AnalysisTests
{
    [TestMethod]
    public void RejitAndTierEvidenceAreOptionalAndVersioned()
    {
        using var files = new Fixture();
        var legacy = files.Index(db => db.Add("jit", new JitRow("t", 2, 1, 3, "M", "F", 1, 3, 2)));
        var path = files.Index(db =>
        {
            foreach (int i in new[] { 0, 1 })
            {
                string tier = i == 0 ? "QuickJitted" : "OptimizedTier1OSR";
                db.Evidence("jitDetailsV1", new Compilation("t", 2, 1, 3, "M", "F", 5 * i, 5 * i + 2, 2,
                    1, 4, i, 123, 32, tier));
                db.Evidence("versionsV1", new MethodVersion("t", 2, 1, 3, 4, i, 123, "F", 5 * i, "Load",
                    tier, 32, "FF", false, i == 1, false, null));
            }
            db.Evidence("inlineV1", new InlineDecision("t", 2, 1, 1, 1, "F", "G", false, "size"));
        }, "new.midx");
        Assert.IsNull(Fixture.Query($"select OptimizationTier from dotnet.jitEvents(r'{legacy}')").Single()[0]);
        Assert.AreEqual(2, Fixture.Query($"select OptimizationTier from dotnet.jitSummary(r'{path}')").Length);
        Assert.AreEqual(1L, Fixture.Query($"select ReJitCount from dotnet.jitSummary(r'{path}',2,5,6)").Single()[0]);
        Assert.AreEqual(true, Fixture.Query($"select IsOsr from dotnet.methodVersions(r'{path}',2,5,6)").Single()[0]);
        Assert.AreEqual("size", Fixture.Query($"select FailureReason from dotnet.inliningDecisions(r'{path}')").Single()[0]);
    }
}
