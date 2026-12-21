#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Time.Tests;

[TestClass]
public class TimeRuntimeV2PushdownTests
{
    [TestMethod]
    public void ReusePermission_RequiresFixedInstantsAndIncludesResolution()
    {
        var request = SourcePlanRequest.Empty(CreateIdentity("interval"));
        var schema = new TimeSchema();
        var start = DateTimeOffset.UnixEpoch.ToString("O");
        var end = DateTimeOffset.UnixEpoch.AddDays(1).ToString("O");
        var seconds = schema.TryPlanSource("interval", request, start, end, "seconds");
        Assert.IsNotNull(seconds.EnumerationReuseKey);
        Assert.AreEqual(RowStreamReplayability.Replayable, seconds.ExecutionPlan.Replayability);
        Assert.AreNotEqual(seconds.EnumerationReuseKey,
            schema.TryPlanSource("interval", request, start, end, "hours").EnumerationReuseKey);
        Assert.IsNull(schema.TryPlanSource("interval", request, "08:00", "09:00", "seconds").EnumerationReuseKey);
    }

    [DataTestMethod]
    [DataRow("seconds")]
    [DataRow("minutes")]
    [DataRow("hours")]
    [DataRow("days")]
    [DataRow("months")]
    [DataRow("years")]
    public void LastRepresentableInstant_IsEmittedExactlyOnce(string resolution)
    {
        var source = new TimeSource(DateTimeOffset.MaxValue, DateTimeOffset.MaxValue, resolution,
            RuntimeV2TestContexts.CreateExecutionContext());
        Assert.AreEqual(DateTimeOffset.MaxValue, source.Chunks.Single().Single().DateTime);
    }

    [TestMethod]
    public void TryPlanSource_WhenDateTimePredicateNaturalOrderAndSliceAreRequested_AcceptsThem()
    {
        var start = DateTimeOffset.Parse("2000-01-01T00:00:00Z");
        var predicate = And(
            GreaterOrEqual("t.DateTime", start.AddMinutes(1)),
            LessOrEqual("DateTime", start.AddMinutes(4)));
        var orderBy = new[]
        {
            new OrderByExpression(new SourceColumnRef("DateTime"), OrderDirection.Ascending)
        };
        var request = CreateRequest("interval", predicate, orderBy, skip: 1, take: 2);

        var result = new TimeSchema().TryPlanSource("interval", request, start, start.AddMinutes(5), "minutes");

        Assert.IsTrue(result.GuaranteedOrderIsUnique);
        Assert.AreEqual("DateTime", result.GuaranteedOrder.Single().Column.Name);
        Assert.AreEqual(OrderDirection.Ascending, result.GuaranteedOrder.Single().Direction);
        Assert.IsNotNull(result.AcceptedPredicate);
        Assert.IsNull(result.ResidualPredicate);
        Assert.AreEqual(1, result.AcceptedOrderBy.Count);
        Assert.AreEqual(0, result.ResidualOrderBy.Count);
        Assert.AreEqual(1, result.AcceptedSkip);
        Assert.IsNull(result.ResidualSkip);
        Assert.AreEqual(2, result.AcceptedTake);
        Assert.IsNull(result.ResidualTake);
        AssertPlanMatchesExecution(result);
    }

    [TestMethod]
    public void TryPlanSource_WhenUnsupportedPredicateOrOrderIsRequested_LeavesSliceResidual()
    {
        var request = CreateRequest(
            "interval",
            Equal("Day", 1),
            [new OrderByExpression(new SourceColumnRef("DateTime"), OrderDirection.Descending)],
            skip: 1,
            take: 2);

        var result = new TimeSchema().TryPlanSource(
            "interval",
            request,
            DateTimeOffset.Parse("2000-01-01T00:00:00Z"),
            DateTimeOffset.Parse("2000-01-01T00:05:00Z"),
            "minutes");

        Assert.IsNull(result.AcceptedPredicate);
        Assert.AreSame(request.Predicate, result.ResidualPredicate);
        Assert.AreEqual(0, result.AcceptedOrderBy.Count);
        Assert.AreEqual(1, result.ResidualOrderBy.Count);
        Assert.IsNull(result.AcceptedSkip);
        Assert.AreEqual(1, result.ResidualSkip);
        Assert.IsNull(result.AcceptedTake);
        Assert.AreEqual(2, result.ResidualTake);
        AssertPlanMatchesExecution(result);
    }

    [TestMethod]
    public void TimeSource_WhenExecutionPlanHasPredicateAndSlice_EmitsFilteredRows()
    {
        var start = DateTimeOffset.Parse("2000-01-01T00:00:00Z");
        var predicate = And(
            GreaterOrEqual("DateTime", start.AddMinutes(1)),
            LessOrEqual("DateTime", start.AddMinutes(4)));
        var executionPlan = new SourceExecutionPlan
        {
            Identity = CreateIdentity("interval"),
            AcceptedPredicate = predicate,
            AcceptedOrderBy = [new OrderByExpression(new SourceColumnRef("DateTime"), OrderDirection.Ascending)],
            AcceptedSkip = 1,
            AcceptedTake = 2
        };
        var source = new TimeSource(
            start,
            start.AddMinutes(5),
            "minutes",
            RuntimeV2TestContexts.CreateExecutionContext(CancellationToken.None, executionPlan: executionPlan));

        var rows = source.Chunks.SelectMany(chunk => chunk).ToArray();

        Assert.AreEqual(2, rows.Length);
        Assert.AreEqual(start.AddMinutes(2), rows[0].DateTime);
        Assert.AreEqual(start.AddMinutes(3), rows[1].DateTime);
    }

    [TestMethod]
    public void DeepSkip_VisitsOnlyThePage()
    {
        var start = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var stop = start.AddYears(26);
        var request = CreateRequest("interval", null, [], 500000000, 10);
        var plan = new TimeSchema().TryPlanSource("interval", request, start.ToString("O"), stop.ToString("O"), "seconds");
        Assert.AreEqual(request.Skip, plan.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(10L, plan.Cardinality.ExactRows);
        Assert.IsTrue(TimeSourcePlanner.TryWindow(start, stop, "seconds", plan.ExecutionPlan,
            out var first, out var count, out _));
        Assert.AreEqual(start.AddSeconds(500000000), first);
        Assert.AreEqual(10L, count);
        var capture = new DataSourceProgressCapture();
        var rows = new TimeSource(start, stop, "seconds", RuntimeV2TestContexts.CreateExecutionContext(
            default, executionPlan: plan.ExecutionPlan, dataSourceProgressCallback: capture.Handler))
            .Chunks.Single();
        Assert.AreEqual(first, rows.First().DateTime);
        Assert.AreEqual(first.AddSeconds(9), rows.Last().DateTime);
        Assert.AreEqual(10L, capture.For("time", DataSourcePhase.RowsRead).Single().RowsProcessed);
        Assert.AreEqual(10L, capture.For("time", DataSourcePhase.End).Single().RowsProcessed);
    }

    [DataTestMethod]
    [DataRow("seconds", TimeSpan.TicksPerSecond, TimeSpan.TicksPerMillisecond)]
    [DataRow("minutes", TimeSpan.TicksPerMinute, TimeSpan.TicksPerSecond)]
    [DataRow("hours", TimeSpan.TicksPerHour, TimeSpan.TicksPerMinute)]
    [DataRow("days", TimeSpan.TicksPerDay, TimeSpan.TicksPerHour)]
    public void FixedPages_AgreeWithStepping(string resolution, long step, long tolerance)
    {
        var start = new DateTimeOffset(2020, 2, 28, 12, 0, 0, TimeSpan.FromHours(5.5)).AddTicks(123);
        var bound = start.AddTicks(step + 1).ToOffset(TimeSpan.FromHours(-4));
        var predicate = And(Compare(SourcePredicateComparisonOperator.GreaterThan, "t.DateTime", bound),
            LessOrEqual("DateTime", start.AddTicks(8 * step)));
        foreach (var delta in new[] { -step, 6 * step - tolerance - 1, 6 * step - tolerance, 10 * step })
        foreach (var skip in new[] { 0L, 2L, long.MaxValue })
        foreach (var take in new[] { 0, 3, 10 })
        {
            var stop = start.AddTicks(delta);
            var expected = new List<DateTimeOffset>();
            for (var t = start; t <= stop.AddTicks(tolerance); t = t.AddTicks(step))
                if (t > bound && t <= start.AddTicks(8 * step)) expected.Add(t);

            var page = expected.Skip((int)Math.Min(skip, expected.Count)).Take(take).ToArray();
            var plan = new TimeSchema().TryPlanSource("interval", CreateRequest("interval", predicate, [], skip, take),
                start.ToString("O"), stop.ToString("O"), resolution);
            Assert.AreEqual(page.LongLength, plan.Cardinality.ExactRows);
            var actual = new TimeSource(start, stop, resolution,
                RuntimeV2TestContexts.CreateExecutionContext(default, executionPlan: plan.ExecutionPlan))
                .Chunks.SelectMany(c => c).Select(t => t.DateTime).ToArray();
            CollectionAssert.AreEqual(page, actual);
            Assert.IsTrue(actual.All(t => t.Offset == start.Offset));
        }
    }

    [TestMethod]
    public void CalendarAndExcludedInstants_KeepSequentialStepping()
    {
        var jan = new DateTimeOffset(2020, 1, 31, 0, 0, 0, TimeSpan.Zero);
        var leap = jan.AddMonths(1);
        Check(jan, "months", null, leap.AddMonths(1));
        Check(leap, "years", null, leap.AddYears(2));
        Check(jan, "seconds", Compare(SourcePredicateComparisonOperator.NotEqual, "DateTime", jan), jan.AddSeconds(3));
        var request = CreateRequest("interval", Equal("Day", 1), [], 1, 3);
        Assert.IsNull(new TimeSchema().TryPlanSource("interval", request, jan.ToString("O"), leap.ToString("O"),
            "seconds").Cardinality.ExactRows);

        static void Check(DateTimeOffset start, string resolution, SourcePredicateExpression? predicate,
            DateTimeOffset expected)
        {
            var stop = start.AddYears(4);
            var plan = new TimeSchema().TryPlanSource("interval", CreateRequest("interval", predicate, [], 2, 1),
                start.ToString("O"), stop.ToString("O"), resolution);
            Assert.IsNull(plan.Cardinality.ExactRows);
            Assert.AreEqual(expected, new TimeSource(start, stop, resolution,
                RuntimeV2TestContexts.CreateExecutionContext(default, executionPlan: plan.ExecutionPlan))
                .Chunks.Single().Single().DateTime);
        }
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
        return new SourceIdentity("time", "time", "time", sourceName);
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
