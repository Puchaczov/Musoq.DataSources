using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Json;
using Musoq.DataSources.RepresentativeTests.Components;
using Musoq.DataSources.SeparatedValues;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;
using static Musoq.DataSources.RepresentativeTests.DiscoveryMeasurements;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class DiscoveryCountTests
{
    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CountOnlyAcceptedWork(bool csv)
    {
        var path = Path.GetTempFileName();
        try
        {
            WriteRows(path, csv, 100);
            ISchema schema = csv ? new SeparatedValuesSchema() : new JsonSchema();
            var request = Request(csv);
            SourcePlanResult Plan(SourcePlanRequest offered) => schema.TryPlanSource(
                request.Identity.MethodName, offered, csv ? [path, true, 0] : [path]);
            Assert.AreEqual(10L, Plan(request).Cardinality.ExactRows);
            Assert.AreEqual(0L, Plan(request with { Skip = long.MaxValue, Take = long.MaxValue }).Cardinality.ExactRows);
            Assert.AreEqual(0L, Plan(request with { Take = 0 }).Cardinality.ExactRows);
            var ordered = Plan(request with { OrderBy = [new(new("Id"), OrderDirection.Descending)] });
            Assert.AreEqual(100L, ordered.Cardinality.ExactRows);
            Assert.AreEqual(90L, ordered.ResidualSkip);
            var id = new SourcePredicateColumn(new SourceColumnRef("Id"));
            var positive = new SourcePredicateComparison(SourcePredicateComparisonOperator.GreaterOrEqual,
                id, new SourcePredicateLiteral(10L));
            var reject = new SourcePredicateComparison(SourcePredicateComparisonOperator.LessThan,
                id, new SourcePredicateLiteral("bad"));
            var filtered = Plan(request with { Predicate = positive });
            Assert.AreEqual(0L, filtered.Cardinality.LowerBound);
            Assert.AreEqual(10L, filtered.Cardinality.UpperBound);
            var partial = Plan(request with
            {
                Predicate = new SourcePredicateLogical(SourcePredicateLogicalOperator.And, positive, reject)
            });
            Assert.IsNull(partial.ExecutionPlan.AcceptedSkip);
            Assert.AreEqual(reject, partial.ResidualPredicate);
            Assert.AreEqual(100L, partial.Cardinality.UpperBound);
            Assert.AreEqual(100L, Plan(request with { Predicate = reject }).Cardinality.ExactRows);

            var literal = path.Replace('\\', '/');
            var source = csv ? $"separatedvalues.comma('{literal}', true, 0)" : $"json.file('{literal}')";
            foreach (var filter in new[] { "", "where Id >= 10l", "where Id > 200l" })
            {
                var sql = $"select Id from {source} {filter} skip 90 take 20";
                using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new RepresentativeSchemaProvider());
                CollectionAssert.AreEqual(filter == "" ? Enumerable.Range(90, 10).Select(i => (long)i).ToArray() : [],
                    query.Run().Select(r => csv ? r.GetValue<long?>(0)!.Value : r.GetValue<long>(0)).ToArray());
            }
            WriteRows(path, csv, 3);
            Assert.AreEqual(3L, Plan(request with { Skip = null }).Cardinality.ExactRows);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void EmptyDiscoveryHasAnExactZero()
    {
        var path = Path.GetTempFileName();
        try
        {
            WriteRows(path, false, 0);
            var plan = new JsonSchema().TryPlanSource("file",
                Request(false) with { RequiredColumns = [], Skip = null, Take = null }, path);
            Assert.AreEqual(0L, plan.Cardinality.ExactRows);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void SampleAndPendingDescriptorDoNotProveTheCurrentTotal()
    {
        var path = Path.GetTempFileName();
        try
        {
            WriteRows(path, true, 100);
            var request = Request(true) with { Skip = null, Take = null };
            var schema = new SeparatedValuesSchema();
            var sample = request with
            {
                SourceRuntimeSettings = new Dictionary<string, string> { ["separatedvalues.inference_max_rows"] = "2" }
            };
            SourcePlanResult Plan(SourcePlanRequest offered) => schema.TryPlanSource("comma", offered, path, true, 0);
            Assert.IsNull(Plan(sample).Cardinality.UpperBound);
            Assert.AreEqual(7L, Plan(sample with { Take = 7 }).Cardinality.UpperBound);
            var context = RuntimeV2TestContexts.CreateExecutionContext(sourceRuntimeSettings: request.SourceRuntimeSettings);
            schema.DescribeSource("comma", new SourceDescribeContext(request.Identity, context), path, true, 0);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.AreEqual(100L, Plan(request).Cardinality.ExactRows);
            schema.DescribeSource("comma", new SourceDescribeContext(request.Identity, context), path, true, 0);
            WriteRows(path, true, 101);
            Assert.IsNull(Plan(request).Cardinality.ExactRows);
        }
        finally { File.Delete(path); }
    }
}
