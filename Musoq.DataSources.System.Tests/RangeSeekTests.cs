#nullable enable
using System;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class RangeSeekTests
{
    private static SourcePlanResult Plan(long first, long end, long skip, long take, params long[] exclusions)
    {
        SourcePredicateExpression? predicate = null;
        foreach (var value in exclusions)
        {
            var term = new SourcePredicateComparison(SourcePredicateComparisonOperator.NotEqual,
                new SourcePredicateColumn(new SourceColumnRef("Value")), new SourcePredicateLiteral(value));
            predicate = predicate == null ? term : new SourcePredicateLogical(SourcePredicateLogicalOperator.And, predicate, term);
        }

        var request = SourcePlanRequest.Empty(new SourceIdentity("system", "s", "s", "range")) with
        {
            Predicate = predicate, Skip = skip, Take = take, OrderBy = [new(new("Value"), OrderDirection.Ascending)]
        };
        var result = new SystemSchema().TryPlanSource("range", request, first, end);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(1, result.AcceptedOrderBy.Count);
        Assert.AreEqual(skip, result.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(take, result.ExecutionPlan.AcceptedTake);
        return result;
    }

    private static long[] Read(long first, long end, SourcePlanResult plan, CancellationToken token = default)
    {
        var context = RuntimeV2TestContexts.CreateExecutionContext(token, executionPlan: plan.ExecutionPlan);
        return new RangeSource(first, end, context).Chunks.SelectMany(c => c).Select(r => r.Value).ToArray();
    }

    [TestMethod]
    public void ExclusionsCrossTheNewCandidate()
    {
        CollectionAssert.AreEqual(new long[] { 7, 8, 9 }, Read(0, 12, Plan(0, 12, 4, 3, 6, 2, 5, 5, -1, 13)));
        var random = new Random(66);
        foreach (var start in new[] { long.MinValue, -13L, long.MaxValue - 32 })
        for (var pass = 0; pass < 100; pass++)
        {
            var length = random.Next(32);
            var excluded = Enumerable.Range(0, random.Next(16)).Select(_ => start + random.Next(32)).ToArray();
            var skip = random.Next(33);
            var take = random.Next(20);
            var expected = Enumerable.Range(0, length).Select(i => start + i)
                .Where(i => !excluded.Contains(i)).Skip(skip).Take(take).ToArray();
            var plan = Plan(start, start + length, skip, take, excluded);
            Assert.AreEqual(expected.LongLength, plan.Cardinality.ExactRows);
            CollectionAssert.AreEqual(expected, Read(start, start + length, plan));
        }
    }

    [TestMethod]
    public void CancelledPageStopsBeforeOutput()
    {
        var plan = Plan(0, 2000, 500, 10, 42);
        Assert.Throws<OperationCanceledException>(() => Read(0, 2000, plan, new CancellationToken(true)));
    }

    [TestMethod]
    public void MeasureSeek()
    {
        foreach (var skip in new[] { 4, 250000 })
        foreach (var exclusions in new long[][] { [], [2], [6, 2, 5, 8, 9] })
        {
            var plan = Plan(0, 300000, skip, 10, exclusions);
            var expected = Enumerable.Range(0, 300000).Where(i => !exclusions.Contains(i)).Skip(skip).Take(10).Sum(i => (long)i);
            var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan);
            ProviderMeasurement.Run($"skip-{skip}-{exclusions.Length}", () =>
                new RangeSource(0, 300000, context).Chunks.SelectMany(c => c).Sum(r => r.Value), expected, 16);
        }
    }
}
