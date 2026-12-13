using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class PlanningTests
{
    private static SourcePlanRequest Request(SourcePredicateExpression? predicate) =>
        new()
        {
            Identity = new SourceIdentity("dotnet", "dotnet", "a", "threadSamples"),
            Predicate = predicate,
        };

    private static SourcePredicateComparison Equal(string name, object value) =>
        new(
            SourcePredicateComparisonOperator.Equal,
            new SourcePredicateColumn(new SourceColumnRef(name)),
            new SourcePredicateLiteral(value)
        );

    private static SourcePlanResult Plan(SourcePlanRequest request) =>
        new DotNetSchema().TryPlanSource("threadSamples", request);

    [TestMethod]
    public void SplitsConjunctionWithoutDisclosingValues()
    {
        var left = Equal("a.ProcessId", 123456);
        var right = Equal("unknown", "sensitive");
        var plan = Plan(
            Request(new SourcePredicateLogical(SourcePredicateLogicalOperator.And, left, right))
        );
        Assert.AreSame(left, plan.AcceptedPredicate);
        Assert.AreSame(right, plan.ResidualPredicate);
        Assert.IsFalse(plan.Diagnostics.Single().Message.Contains("123456"));
        Assert.IsFalse(plan.Diagnostics.Single().Message.Contains("sensitive"));
    }

    [TestMethod]
    public void CancellationStopsPlanning() =>
        Assert.ThrowsException<OperationCanceledException>(() =>
            Plan(Request(null) with { CancellationToken = new CancellationToken(true) })
        );

    [TestMethod]
    public void UnsupportedDisjunctionRemainsIntact()
    {
        var predicate = new SourcePredicateLogical(
            SourcePredicateLogicalOperator.Or,
            Equal("ProcessId", 1),
            Equal("unknown", 2)
        );
        var plan = Plan(Request(predicate));
        Assert.IsNull(plan.AcceptedPredicate);
        Assert.AreSame(predicate, plan.ResidualPredicate);
    }

    [TestMethod]
    public void PatternFailuresPreserveTypedExceptions()
    {
        using var f = new Fixture();
        var path = f.Index(db =>
            db.Add("threadSamples", new SampleRow("a", 1, 2, 3, null, null, "name"))
        );
        using var store = Store.Read(path, default);
        var options = new ReadOptions(null, [])
        {
            Where = "matches1([MethodName])",
            Patterns = [_ => throw new System.Text.RegularExpressions.RegexMatchTimeoutException()],
        };
        Assert.ThrowsException<System.Text.RegularExpressions.RegexMatchTimeoutException>(() =>
            store.Rows<SampleRow>(Relation.Find("threadSamples"), options).ToArray()
        );
    }
}
