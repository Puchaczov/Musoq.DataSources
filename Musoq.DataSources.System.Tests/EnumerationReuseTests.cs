using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class EnumerationReuseTests
{
    [TestMethod]
    public void KeysDistinguishBoundsAndDoNotAuthorizeUnknownOrSlicedReads()
    {
        var schema = new SystemSchema();
        var request = SourcePlanRequest.Empty(new SourceIdentity("system", "range", "ctx", "s"));
        var result = schema.TryPlanSource("range", request, 6);
        Assert.IsNotNull(result.EnumerationReuseKey);
        Assert.AreEqual(RowStreamReplayability.Replayable, result.Replayability);
        Assert.AreEqual(result.Replayability, result.ExecutionPlan.Replayability);
        Assert.AreEqual(result.EnumerationReuseKey, schema.TryPlanSource("range", request, 0L, 6L).EnumerationReuseKey);
        Assert.AreNotEqual(result.EnumerationReuseKey, schema.TryPlanSource("range", request, 1, 6).EnumerationReuseKey);
        Assert.IsNull(schema.TryPlanSource("range", request).EnumerationReuseKey);
        Assert.IsNull(schema.TryPlanSource("range", request with { Take = 1 }, 6).EnumerationReuseKey);
        Assert.IsNull(schema.TryPlanSource("range", request, "6").EnumerationReuseKey);
    }

    [DataTestMethod]
    [DataRow("select a.Value > all (select b.Value from system.dual() b) as Result from system.range(8l) a")]
    [DataRow("select (select b.Value from system.dual() b where b.Value <= a.Value order by b.Value desc take 1) as Result from system.range(8l) a")]
    public void FixedLookup_OpensOncePerExecution(string sql)
    {
        var optimized = new FixedLookup(true);
        var control = new FixedLookup(false);
        using var candidate = Compile(optimized);
        using var reference = Compile(control);
        for (var pass = 1; pass <= 2; pass++)
        {
            var expected = reference.Run().Select(r => r.ReadValue(0)).ToArray();
            CollectionAssert.AreEqual(expected, candidate.Run().Select(r => r.ReadValue(0)).ToArray());
            Assert.AreEqual(8, expected.Length);
            Assert.AreEqual(pass, optimized.Opens);
            Assert.AreEqual(pass * 8, control.Opens);
        }

        Musoq.Runtime.CompiledQuery Compile(ISchemaProvider provider) =>
            InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(), provider,
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    // Bind a fixed lookup to an argument-free scan to check the correlated scalar path.
    // ReuseMeasurements separately exercises the public integral range overload.
    private sealed class FixedLookup(bool permit) : SystemSchema, ISchemaProvider
    {
        public int Opens;
        public ISchema GetSchema(string schema) => this;

        public override ISchemaTable GetTableByName(string name, SourceMetadataContext context, params object[] parameters)
            => new RangeTable();

        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
        {
            if (name != "dual") return base.TryPlanSource(name, request, parameters);
            var fixedPlan = base.TryPlanSource("range", request, 4L);
            return permit ? fixedPlan : fixedPlan with { EnumerationReuseKey = null };
        }

        public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context, TArguments arguments)
        {
            if (name != "dual") return base.GetRowSource<T, TArguments>(name, context, arguments);
            global::System.Threading.Interlocked.Increment(ref Opens);
            return EnsureSourceType<T, RangeItemEntity>(name, new RangeSource(0, 4, context));
        }
    }
}
