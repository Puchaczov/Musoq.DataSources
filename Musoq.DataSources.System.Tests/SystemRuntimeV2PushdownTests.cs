#nullable enable

using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public class SystemRuntimeV2PushdownTests
{
    [TestMethod]
    public void HugeSeekVisitsExclusionsWithoutScanningTheOffset()
    {
        const long end = 1_000_000_000_000;
        const long skip = 500_000_000_000;
        Assert.AreEqual(skip + 1, RangeSource.Seek(0, end, skip, [42]));
        Assert.AreEqual(0L, RangeSource.Seek(long.MinValue, long.MaxValue, long.MaxValue, [-42]));
        var consecutive = Enumerable.Range(1, 100).Select(i => (long)i).ToHashSet();
        Assert.AreEqual(101L, RangeSource.Seek(0, end, 1, consecutive));
        Assert.AreEqual(201L, RangeSource.Seek(0, end, 101, consecutive));
        var predicate = Compare(SourcePredicateComparisonOperator.NotEqual, "Value", 42L);
        var result = new SystemSchema().TryPlanSource("range", CreateRequest("range", predicate,
            [new(new("Value"), OrderDirection.Ascending)], skip, 10), end);
        Assert.AreEqual(skip, result.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(10L, result.Cardinality.ExactRows);
        var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: result.ExecutionPlan);
        CollectionAssert.AreEqual(Enumerable.Range(1, 10).Select(n => skip + n).ToArray(),
            new RangeSource(0, end, context).Chunks.Single().Select(row => row.Value).ToArray());
    }

    [TestMethod]
    public void CountsDescribeSourceOutputBeforeResiduals()
    {
        var schema = new SystemSchema();
        var exclusion = Compare(SourcePredicateComparisonOperator.NotEqual, "Value", 550L);
        var predicate = And(And(GreaterOrEqual("Value", 500L), LessThan("Value", 600L)), And(exclusion, exclusion));
        var request = CreateRequest("range", predicate, [], null, null);
        Assert.AreEqual(99L, schema.TryPlanSource("range", request, 1000000L).Cardinality.ExactRows);
        var page = schema.TryPlanSource("range", request with { Skip = 10, Take = 20 }, 1000000L);
        Assert.AreEqual(20L, page.Cardinality.ExactRows);
        var source = new RangeSource(0, 1000000, RuntimeV2TestContexts.CreateExecutionContext(executionPlan: page.ExecutionPlan));
        CollectionAssert.AreEqual(Enumerable.Range(510, 20).Select(i => (long)i).ToArray(),
            source.Chunks.SelectMany(chunk => chunk).Select(r => r.Value).ToArray());
        var partial = request with { Predicate = And(GreaterOrEqual("Value", 7L), LessThan("Value", 8.5)), Take = 1 };
        Assert.AreEqual(3L, schema.TryPlanSource("range", partial, 10).Cardinality.ExactRows);
        Assert.IsNull(schema.TryPlanSource("range", request, "dynamic").Cardinality.ExactRows);
        var unfiltered = request with { Predicate = null };
        Assert.IsNull(schema.TryPlanSource("range", unfiltered, long.MinValue, long.MaxValue).Cardinality.ExactRows);
        Assert.AreEqual(7L, schema.TryPlanSource("range", unfiltered with { Take = 7 },
            long.MinValue, long.MaxValue).Cardinality.ExactRows);
        Assert.AreEqual(7L, schema.TryPlanSource("range", unfiltered with { Take = 7 }).Cardinality.UpperBound);
    }

    [TestMethod]
    public void FixedCountsMatchIndependentPages()
    {
        var schema = new SystemSchema();
        for (var start = -4; start < 5; start++)
        for (var end = -4; end < 5; end++)
        for (var skip = 0; skip <= 9; skip += 3)
        for (var take = 0; take <= 6; take += 2)
        {
            var predicate = Compare(SourcePredicateComparisonOperator.NotEqual, "Value", 1L);
            var plan = schema.TryPlanSource("range", CreateRequest("range", predicate, [], skip, take), start, end);
            var expected = Enumerable.Range(start, global::System.Math.Max(0, end - start))
                .Where(i => i != 1).Skip(skip).Take(take).LongCount();
            Assert.AreEqual(expected, plan.Cardinality.ExactRows);
            var source = new RangeSource(start, end, RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan));
            Assert.AreEqual(expected, source.Chunks.SelectMany(chunk => chunk).LongCount());
        }
    }

    [TestMethod, Timeout(5000)]
    public void SkipAcrossInt64Boundary_SeeksWithoutOverflowOrScanning()
    {
        var plan = SourceExecutionPlan.Empty(CreateIdentity("range")) with { AcceptedSkip = long.MaxValue, AcceptedTake = 3 };
        var source = new RangeSource(long.MinValue, long.MaxValue, RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan));
        CollectionAssert.AreEqual(new long[] { -1, 0, 1 }, source.Chunks.Single().Select(row => row.Value).ToArray());
    }

    [TestMethod]
    public void TryPlanSource_WhenRangePredicateNaturalOrderAndSliceAreRequested_AcceptsThem()
    {
        var predicate = And(GreaterOrEqual("r.Value", 2L), LessThan("Value", 8L));
        var orderBy = new[]
        {
            new OrderByExpression(new SourceColumnRef("Value"), OrderDirection.Ascending)
        };
        var request = CreateRequest("range", predicate, orderBy, skip: 1, take: 2);

        var result = new SystemSchema().TryPlanSource("range", request, 0, 10);

        Assert.IsTrue(result.GuaranteedOrderIsUnique);
        Assert.AreEqual("Value", result.GuaranteedOrder.Single().Column.Name);
        Assert.AreEqual(OrderDirection.Ascending, result.GuaranteedOrder.Single().Direction);
        Assert.IsNotNull(result.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(1, result.AcceptedOrderBy.Count);
        Assert.AreEqual(0, result.ResidualOrderBy.Count);
        Assert.AreEqual(1, result.AcceptedSkip);
        Assert.AreEqual(2, result.AcceptedTake);
        AssertPlanMatchesExecution(result);
    }

    [TestMethod]
    public void TryPlanSource_WhenDualIsRequested_RejectsAll()
    {
        var request = CreateRequest("dual", Equal("Value", 1L), [], skip: null, take: null);

        var result = new SystemSchema().TryPlanSource("dual", request);

        Assert.IsNull(result.AcceptedPredicate);
        Assert.AreSame(request.Predicate, result.ResidualPredicate);
        Assert.AreEqual(0, result.AcceptedColumns.Count);
    }

    [TestMethod]
    public void RangeSource_WhenExecutionPlanHasPredicateAndSlice_EmitsFilteredRows()
    {
        var predicate = And(GreaterOrEqual("Value", 3L), LessOrEqual("Value", 7L));
        var executionPlan = new SourceExecutionPlan
        {
            Identity = CreateIdentity("range"),
            AcceptedPredicate = predicate,
            AcceptedOrderBy = [new OrderByExpression(new SourceColumnRef("Value"), OrderDirection.Ascending)],
            AcceptedSkip = 1,
            AcceptedTake = 2
        };
        var source = new RangeSource(0, 10, RuntimeV2TestContexts.CreateExecutionContext(executionPlan: executionPlan));

        var values = source.Chunks.SelectMany(chunk => chunk).Select(row => row.Value).ToArray();

        CollectionAssert.AreEqual(new[] { 4L, 5L }, values);
    }

    [TestMethod, Timeout(5000)]
    public void AcceptedBounds_SeekToLastRows_AndExcludeBeforePaging()
    {
        var predicate = And(GreaterOrEqual("Value", long.MaxValue - 5),
            And(LessOrEqual("Value", long.MaxValue), Compare(SourcePredicateComparisonOperator.NotEqual, "Value", long.MaxValue - 4)));
        var plan = new SystemSchema().TryPlanSource("range", CreateRequest("range", predicate, [], 1, 2)).ExecutionPlan;
        var source = new RangeSource(long.MinValue, long.MaxValue, RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan));
        CollectionAssert.AreEqual(new[] { long.MaxValue - 3, long.MaxValue - 2 }, source.Chunks.Single().Select(row => row.Value).ToArray());
    }

    [TestMethod]
    public void PartialBounds_LeaveNonIntegralComparisonAndSliceForCore()
    {
        var lower = GreaterOrEqual("Value", 4L);
        var upper = LessOrEqual("Value", 5.25);
        var result = new SystemSchema().TryPlanSource("range", CreateRequest("range", And(lower, upper), [], 1, 2));
        Assert.AreSame(lower, result.AcceptedPredicate);
        Assert.AreSame(upper, result.ResidualPredicate);
        Assert.IsNull(result.ExecutionPlan.AcceptedSkip);
        Assert.IsNull(result.ExecutionPlan.AcceptedTake);
    }

    private static SourcePlanRequest CreateRequest(
        string sourceName,
        SourcePredicateExpression? predicate,
        IReadOnlyList<OrderByExpression> orderBy,
        long? skip,
        long? take)
    {
        return new SourcePlanRequest
        {
            Identity = CreateIdentity(sourceName),
            RequiredColumns = [],
            SourceRuntimeSettings = new Dictionary<string, string>(),
            Predicate = predicate,
            OrderBy = orderBy,
            Skip = skip,
            Take = take
        };
    }

    private static void AssertPlanMatchesExecution(SourcePlanResult result)
    {
        Assert.AreSame(result.AcceptedPredicate, result.ExecutionPlan.AcceptedPredicate);
        Assert.AreEqual(result.AcceptedOrderBy.Count, result.ExecutionPlan.AcceptedOrderBy.Count);
        Assert.AreEqual(result.AcceptedSkip, result.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(result.AcceptedTake, result.ExecutionPlan.AcceptedTake);
        Assert.AreEqual(0, result.AcceptedColumns.Count);
        Assert.AreEqual(0, result.ExecutionPlan.AcceptedColumns.Count);
    }

    private static SourceIdentity CreateIdentity(string sourceName)
    {
        return new SourceIdentity("system", "system", "system", sourceName);
    }

    private static SourcePredicateLogical And(SourcePredicateExpression left, SourcePredicateExpression right)
    {
        return new SourcePredicateLogical(SourcePredicateLogicalOperator.And, left, right);
    }

    private static SourcePredicateComparison Equal(string columnName, object value)
    {
        return Compare(SourcePredicateComparisonOperator.Equal, columnName, value);
    }

    private static SourcePredicateComparison GreaterOrEqual(string columnName, object value)
    {
        return Compare(SourcePredicateComparisonOperator.GreaterOrEqual, columnName, value);
    }

    private static SourcePredicateComparison LessOrEqual(string columnName, object value)
    {
        return Compare(SourcePredicateComparisonOperator.LessOrEqual, columnName, value);
    }

    private static SourcePredicateComparison LessThan(string columnName, object value)
    {
        return Compare(SourcePredicateComparisonOperator.LessThan, columnName, value);
    }

    private static SourcePredicateComparison Compare(
        SourcePredicateComparisonOperator op,
        string columnName,
        object value)
    {
        return new SourcePredicateComparison(
            op,
            new SourcePredicateColumn(new SourceColumnRef(columnName)),
            new SourcePredicateLiteral(value));
    }
}
