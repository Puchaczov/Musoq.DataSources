using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class RangePlanningMeasurements
{
    [TestMethod]
    public void AsymmetricJoin()
    {
        var request = SourcePlanRequest.Empty(new SourceIdentity("system", "s", "s", "range"));
        var schema = new SystemSchema();
        object[] args = [100_000L];
        ProviderMeasurement.Run("plan", () =>
            schema.TryPlanSource("range", request, args).ExecutionPlan.AcceptedColumns.Count, 0, 1000);

        const string sql = "select x.Value, y.Value from system.range(32l) x " +
                           "inner join system.range(50000l) y on x.Value = y.Value";
        foreach (var facts in new[] { false, true })
        {
            var provider = new RangeProvider(facts);
            ProviderMeasurement.Profile(sql, provider);
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
            var values = query.Run().Select(r => (r.GetValue<long>(0), r.GetValue<long>(1))).Order().ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, 32).Select(i => ((long)i, (long)i)).ToArray(), values);
            ProviderMeasurement.Run(facts ? "join" : "no-facts", () =>
            {
                long sum = 0;
                foreach (var row in query.Run()) sum += row.GetValue<long>(0) + row.GetValue<long>(1);
                return sum;
            }, 992, 3);
        }
    }

    private sealed class RangeProvider(bool facts) : SystemSchema, ISchemaProvider
    {
        public ISchema GetSchema(string schema) => this;

        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
        {
            var plan = base.TryPlanSource(name, request, parameters);
            return facts ? plan : plan with { Cardinality = CardinalityEstimate.Unknown("Control"), KeyStatistics = null };
        }
    }
}
