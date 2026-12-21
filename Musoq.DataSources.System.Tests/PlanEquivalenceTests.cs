using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class PlanEquivalenceTests
{
    [DataTestMethod]
    [DataRow("select Value from system.range(20l) where Value between 3l and 9l order by Value skip 1 take 3")]
    [DataRow("select Value from system.range(20l) where 3l < Value and Value <> 7l and Value < 10l")]
    [DataRow("select a.Value, b.Value from system.range(8l) a left outer join system.range(8l) b on a.Value = b.Value and b.Value between 2l and 4l order by a.Value")]
    public void ProviderAndResidualEvaluationAgree(string sql)
    {
        var expected = Read(false);
        var actual = Read(true);
        Assert.IsTrue(expected.Length > 0);
        Assert.AreEqual(expected.Length, actual.Length);
        for (var index = 0; index < actual.Length; index++)
            CollectionAssert.AreEqual(expected[index], actual[index]);

        object[][] Read(bool optimize)
        {
            using var query = InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(),
                new Provider(optimize), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
            return query.Run().Select(row => row.ReadValues()).ToArray();
        }
    }

    private sealed class Provider(bool optimize) : ISchemaProvider
    {
        public ISchema GetSchema(string schema) => optimize ? new SystemSchema() : new ResidualSchema();
    }

    private sealed class ResidualSchema : SystemSchema
    {
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
            => SourcePlanResult.RejectAll(request);
    }
}
