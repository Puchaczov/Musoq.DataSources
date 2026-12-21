using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.FlatFile;
using Musoq.DataSources.RepresentativeTests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class OrderBoundaryTests
{
    [TestMethod]
    public void NaturalKeysCrossChunks()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, Enumerable.Repeat("x", 8200));
            using var lines = InstanceCreatorHelpers.CompileWithoutSettings(
                $"select LineNumber from flatfile.file('{path.Replace('\\', '/')}')", new FlatProvider());
            using var times = InstanceCreatorHelpers.CompileWithoutSettings(
                "select DateTime from time.interval('2000-01-01T00:00:00.0000000+00:00', '2000-01-01T02:16:39.0000000+00:00', 'seconds')",
                new RepresentativeSchemaProvider());
            var start = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            for (var pass = 0; pass < 2; pass++)
            {
                CollectionAssert.AreEqual(Enumerable.Range(1, 8200).ToArray(),
                    lines.Run().Select(r => r.GetValue<int>(0)).ToArray());
                CollectionAssert.AreEqual(Enumerable.Range(0, 8200).Select(i => start.AddSeconds(i)).ToArray(),
                    times.Run().Select(r => r.GetValue<DateTimeOffset>(0)).ToArray());
            }
        }
        finally { File.Delete(path); }
    }

    [DataTestMethod]
    [DataRow("1")]
    [DataRow("4")]
    public void NullablePrefixTiesAcrossChunksRetainStableOrder(string workers)
    {
        var path = Path.GetTempFileName();
        try
        {
            var rows = Enumerable.Range(0, 8200).Select(i => new
            {
                Id = i, K = i < 2 ? (int?)null : i <= 4096 ? 1 : 2
            }).ToArray();
            File.WriteAllText(path, JsonSerializer.Serialize(rows));
            var source = $"json.file('{path.Replace('\\', '/')}')";
            foreach (var suffix in new[] { "", ", j.Id desc" })
            {
                var sql = $"select j.Id, j.K from {source} j order by j.K{suffix} skip 4095 take 3";
                using var query = InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString(),
                    new RepresentativeSchemaProvider(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(
                        new Dictionary<string, string> { ["json.max_parallelism"] = workers }));
                var expected = rows.OrderBy(r => r.K).ThenBy(r => suffix == "" ? r.Id : -r.Id)
                    .Skip(4095).Take(3).Select(r => (long)r.Id).ToArray();
                for (var pass = 0; pass < 2; pass++)
                    CollectionAssert.AreEqual(expected, query.Run().Select(r => r.GetValue<long>(0)).ToArray());
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RequestedGitOrderDoesNotImplyNaturalOrder()
    {
        var request = SourcePlanRequest.Empty(new SourceIdentity("git", "t", "t", "tags")) with
        {
            OrderBy = [new(new("CanonicalName"), OrderDirection.Ascending)]
        };
        var plan = new Git.GitSchema().TryPlanSource("tags", request, ".");
        Assert.AreEqual(1, plan.ExecutionPlan.AcceptedOrderBy.Count);
        Assert.AreEqual(0, plan.GuaranteedOrder.Count);
        Assert.IsFalse(plan.GuaranteedOrderIsUnique);
    }

    private sealed class FlatProvider : ISchemaProvider
    {
        public ISchema GetSchema(string schema) => new FlatFileSchema();
    }
}
