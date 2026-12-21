using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Json;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class PredicateMeasurements
{
    private string _path = null!;
    private string Source => $"json.file('{_path.Replace('\\','/')}')";

    [TestInitialize]
    public void Create()
    {
        _path = Path.GetTempFileName();
        File.WriteAllText(_path, """
            [{"Id":1,"K":null,"Label":"a_b"},{"Id":2,"K":1,"Label":"A_b"},
             {"Id":3,"K":2,"Label":"a_b"},{"Id":4,"K":2,"Label":"axb"},{"Id":5,"K":4,"Label":"I"}]
            """);
    }

    [TestCleanup]
    public void Remove() => File.Delete(_path);

    [TestMethod]
    public void NullableBetween()
    {
        foreach (var filter in new[] { "j.K between 2l and 3l", "j.K >= 2l and j.K <= 3l" })
        foreach (var limit in new[] { 2, 1, 0 })
        {
            var provider = new Recorder(limit);
            var sql = $"select j.Id from {Source} j where {filter} order by j.Id";
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
            CollectionAssert.AreEqual(new long[] { 3, 4 }, query.Run().Select(r => r.GetValue<long>(0)).ToArray());
            provider.Check(sql);
            ProviderMeasurement.Run($"bound-{(filter.Contains("between") ? "split" : "and")}-{limit}",
                () => query.Run().Sum(r => r.GetValue<long>(0)), 7, 15);
            ProviderMeasurement.Profile(sql, new Recorder(limit));
        }
    }

    [TestMethod]
    public void IncompatibleBoundRemainsResidual()
    {
        var request = SourcePlanRequest.Empty(new SourceIdentity("json", "j", "j", "file"));
        var key = new SourcePredicateColumn(new SourceColumnRef("K"));
        var lower = new SourcePredicateComparison(SourcePredicateComparisonOperator.GreaterOrEqual,
            key, new SourcePredicateLiteral(2L));
        var upper = new SourcePredicateComparison(SourcePredicateComparisonOperator.LessOrEqual,
            key, new SourcePredicateLiteral("invalid"));
        var result = new JsonSchema().TryPlanSource("file", request with
        {
            Predicate = new SourcePredicateLogical(SourcePredicateLogicalOperator.And, lower, upper),
            Take = 1
        }, _path);
        Assert.AreEqual(lower, result.ExecutionPlan.AcceptedPredicate);
        Assert.AreEqual(upper, result.ResidualPredicate);
        Assert.IsNull(result.ExecutionPlan.AcceptedTake);
    }

    [TestMethod]
    public void Guards()
    {
        var inner = $"select j.Id, j.K from {Source} j where j.K >= 2l and ToUpper(j.Label) = 'A_B'";
        Check($"select d.Id from ({inner}) d", "3");
        Check($"with d as ({inner}) select d.Id from d", "3");
        Check($"select j.Id from {Source} j where j.K >= 2l or ToUpper(j.Label) = 'A_B' order by j.Id", "1,2,3,4,5");
        Check($"select j.Id from {Source} j where j.K >= 1l and ToUpper(j.Label) = 'A_B' order by j.Id desc skip 1 take 1", "2");
        var join = $"select l.Id, r.Id from {Source} l left outer join ";
        var guard = " on l.K = r.K";
        const string order = " order by l.Id, r.Id";
        const string pairs = "1/,2/,3/3,3/4,4/3,4/4,5/";
        Check(join + Source + " r" + guard + " and r.K between 2l and 3l" + order, pairs);
        Check(join + $"(select j.Id, j.K from {Source} j where j.K between 2l and 3l) r" + guard + order, pairs);
    }

    [TestMethod]
    public void Text()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Check($"select j.Id from {Source} j where j.Label = 'I'", "5");
            Check($"select j.Id from {Source} j where j.Label rlike '^a[_]b$' order by j.Id", "1,3");
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private static void Check(string sql, string expected)
    {
        foreach (var limit in new[] { 2, 0 })
        {
            var provider = new Recorder(limit);
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
            Assert.AreEqual(expected, string.Join(",", query.Run().Select(r => string.Join("/", r.ReadValues()))), sql);
            provider.Check(sql);
            ProviderMeasurement.Profile(sql, new Recorder(limit));
        }
    }

    private sealed class Recorder(int limit) : JsonSchema, ISchemaProvider, IQueryScopedRowSourceSchema
    {
        private readonly List<(SourcePlanRequest Request, SourcePlanResult Result)> _plans = [];
        private readonly List<SourceExecutionPlan> _reads = [];

        public ISchema GetSchema(string schema) => this;

        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
        {
            var offered = request.Predicate;
            var subset = limit switch
            {
                0 => null,
                1 when offered is SourcePredicateLogical { Operator: SourcePredicateLogicalOperator.And } andTerm => andTerm.Left,
                _ => offered
            };
            var result = base.TryPlanSource(name, subset == offered ? request :
                request with { Predicate = subset, Skip = null, Take = null }, parameters);
            if (subset != offered)
                result = result with
                {
                    ResidualPredicate = subset == null ? offered : ((SourcePredicateLogical)offered!).Right,
                    ResidualSkip = request.Skip, ResidualTake = request.Take
                };
            _plans.Add((request, result));
            return result;
        }

        RowSource<T> IQueryScopedRowSourceSchema.GetQueryScopedRowSource<T, TMaterializer, TArguments>(
            string name, QueryScopedRowSourceRequest request, TArguments arguments)
        {
            lock (_reads) _reads.Add(request.ExecutionContext.Plan);
            return GetQueryScopedRowSource<T, TMaterializer, TArguments>(name, request, arguments);
        }

        internal void Check(string sql)
        {
            Assert.IsTrue(_reads.Count > 0);
            foreach (var read in _reads)
            {
                var (request, result) = _plans.Last(p => p.Request.Identity == read.Identity);
                Console.WriteLine($"{sql} {read.Identity} columns={string.Join(",", request.RequiredColumns.Select(c => c.Name))} offered={request.Predicate} residual={result.ResidualPredicate} delivered={read.AcceptedPredicate}");
                Assert.AreEqual(result.AcceptedPredicate, read.AcceptedPredicate);
                if (sql.Contains("ToUpper")) Assert.IsTrue(request.RequiredColumns.Any(c => c.Name == "Label"));
                if (sql.Contains(" or ") || read.Identity.Alias == "l")
                    Assert.IsNull(request.Predicate);
                else
                    Assert.IsNotNull(request.Predicate);
                if (request.Predicate is SourcePredicateLogical { Operator: SourcePredicateLogicalOperator.And } terms)
                {
                    Assert.AreEqual(limit switch { 0 => null, 1 => terms.Left, _ => terms }, read.AcceptedPredicate);
                    Assert.AreEqual(limit switch { 0 => terms, 1 => terms.Right, _ => null }, result.ResidualPredicate);
                }
                else if (sql.Contains("between") && read.Identity.Alias != "l")
                    Assert.Fail("Expected both inclusive bounds on the filtered alias.");
                if (result.ResidualPredicate != null || result.ResidualOrderBy.Count > 0)
                {
                    Assert.IsNull(read.AcceptedSkip);
                    Assert.IsNull(read.AcceptedTake);
                }
            }
        }
    }
}
