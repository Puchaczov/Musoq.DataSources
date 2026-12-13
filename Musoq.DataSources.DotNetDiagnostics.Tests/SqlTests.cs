using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.Schema;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class SqlTests
{
    [DataTestMethod]
    [DataRow("ProcessId", 1, true)]
    [DataRow("a.TimestampUs", 3L, true)]
    [DataRow("StackId", 3, false)]
    [DataRow("MethodName", "Run", true)]
    [DataRow("ProcessId", 1d, false)]
    [DataRow("unknown", 1, false)]
    public void PredicatePlan(string column, object value, bool accepted)
    {
        var predicate = new SourcePredicateComparison(
            SourcePredicateComparisonOperator.Equal,
            new SourcePredicateColumn(new SourceColumnRef(column)),
            new SourcePredicateLiteral(value)
        );
        var plan = new DotNetSchema().TryPlanSource(
            "threadSamples",
            new SourcePlanRequest
            {
                Identity = new SourceIdentity("dotnet", "dotnet", "dotnet", "threadSamples"),
                Predicate = predicate,
                RequiredColumns = [new SourceColumnRef("a.MethodName")],
                SourceRuntimeSettings = new Dictionary<string, string>(),
                OrderBy = [],
                Skip = 1,
                Take = 2,
            }
        );
        Assert.AreSame(accepted ? predicate : null, plan.AcceptedPredicate);
        Assert.AreSame(accepted ? null : predicate, plan.ResidualPredicate);
        Assert.AreEqual(accepted ? 1L : null, plan.ExecutionPlan.AcceptedSkip);
        Assert.AreEqual(accepted ? 2L : null, plan.ExecutionPlan.AcceptedTake);
        var options = DiagnosticPlan.Options(
            Relation.Find("threadSamples"),
            plan.ExecutionPlan,
            null
        );
        Assert.AreEqual(accepted ? $"[{column.Split('.').Last()}]=@p1" : null, options.Where);
        Assert.AreEqual("MethodName", options.Columns.Single());
    }

    [DataTestMethod]
    [DataRow("select * from @ where ProcessId=2", "b|2|4|30|null|null|null")]
    [DataRow("select ThreadId as Worker, ProcessId as P from @ where TimestampUs=30", "4|2")]
    [DataRow("select MethodName from @ where ProcessId=1 order by MethodName", "A;A;B")]
    [DataRow("select MethodName from @ where ProcessId=3", "")]
    [DataRow("select ProcessId from @ where StackId is null", "2")]
    [DataRow("select ProcessId from @ where MethodName='B' and TimestampUs>5", "1")]
    [DataRow(
        "select ProcessId from @ where ProcessId=2 or TimestampUs=15 order by ProcessId",
        "1;2"
    )]
    [DataRow("select distinct MethodName from @ where ProcessId=1 order by MethodName", "A;B")]
    [DataRow("select ProcessId,Count(1) from @ group by ProcessId order by ProcessId", "1|3;2|1")]
    [DataRow("select TimestampUs from @ order by TimestampUs desc take 2", "30;15")]
    [DataRow(
        "select TimestampUs from @ where 5<=TimestampUs and TimestampUs<30 order by TimestampUs",
        "5;5;15"
    )]
    [DataRow("select ThreadId from @ where TimestampUs in (5,30) order by ThreadId", "3;3;4")]
    [DataRow("select TimestampUs from @ where TimestampUs not in (5,30)", "15")]
    [DataRow("select TimestampUs from @ where StackId is not null and TimestampUs<>15", "5;5")]
    [DataRow(
        "select TimestampUs from @ where TimestampUs>20 or MethodName='A' order by TimestampUs",
        "5;5;30"
    )]
    [DataRow("select ThreadId from @ where MethodName like 'a%'", "3;3")]
    [DataRow("select ThreadId from @ where MethodName rlike '^A$'", "3;3")]
    [DataRow("select ThreadId from @ where MethodName not rlike '^A$' order by ThreadId", "3;4")]
    [DataRow("select ThreadId from @ where MethodName not like 'a%' order by ThreadId", "3;4")]
    [DataRow("select ThreadId from @ where MethodName='a'", "")]
    [DataRow(
        "select TimestampUs from @ order by ProcessId asc, TimestampUs desc skip 1 take 2",
        "5;5"
    )]
    [DataRow("select TimestampUs from @ where ProcessId=1 order by TimestampUs desc take 1", "15")]
    [DataRow("select TimestampUs from @ where StackId=7 order by TimestampUs desc take 1", "15")]
    [DataRow("select MethodName from @ where ProcessId=1 order by MethodName desc take 1", "B")]
    public void Compiled(string sql, string expected)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            var row = new SampleRow("a", 1, 3, 5, 7, "M", "A");
            db.Add("threadSamples", row);
            db.Add("threadSamples", row);
            db.Add("threadSamples", row with { TimestampUs = 15, MethodName = "B" });
            db.Add("threadSamples", new SampleRow("b", 2, 4, 30, null, null, null));
        });
        var queryText = sql.Replace("@", $"#dotnet.threadSamples(r'{path}')");
        var rows = Fixture.Query(queryText);
        var residual = Fixture.Query(queryText, false);
        Assert.AreEqual(residual.Length, rows.Length);
        for (int i = 0; i < rows.Length; i++)
            CollectionAssert.AreEqual(residual[i], rows[i]);
        Assert.AreEqual(
            expected,
            string.Join(";", rows.Select(r => string.Join("|", r.Select(x => x ?? "null"))))
        );
        if (expected == "")
            Assert.AreEqual(0, rows.Length);
    }

    [DataTestMethod]
    [DataRow(10, 20, 10)]
    [DataRow(15, 25, 5)]
    [DataRow(12, 18, 6)]
    [DataRow(5, 25, 10)]
    [DataRow(20, 25, 0)]
    [DataRow(0, 10, 0)]
    [DataRow(30, 40, 0)]
    [DataRow(15, 15, 0)]
    public void PauseOverlap(int start, int end, int expected)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            db.Add(
                "activities",
                new SpanRow("a", 1, 1, 1, 1, "App", "Work", null, null, null, 10, 20, 10)
            );
            var pause = new PauseRow("a", 1, 1, 2, 2, "GC", start, end, end - start);
            db.Add("gcPauses", pause);
            db.Add("gcPauses", pause with { TraceId = "b" });
            db.Add("gcPauses", pause with { ProcessId = 2 });
        });
        var rows = Fixture.Query(
            $"select OverlapDuration(a.StartUs,a.EndUs,p.StartUs,p.EndUs) as SharedUs from #dotnet.activities(r'{path}') a inner join #dotnet.gcPauses(r'{path}') p on a.TraceId=p.TraceId and a.ProcessId=p.ProcessId and (a.StartUs,a.EndUs) overlaps (p.StartUs,p.EndUs)"
        );
        Assert.AreEqual(expected == 0 ? 0 : 1, rows.Length);
        if (rows.Length != 0)
            Assert.AreEqual((decimal)expected, rows.Single()[0]);
    }

    [DataTestMethod]
    [DataRow("P", "E", "F", 1)]
    [DataRow("p", "E", "F", 0)]
    [DataRow("P", "Other", "F", 0)]
    [DataRow("P", "E", "Other", 0)]
    public void SelectedField(string provider, string evt, string field, int expected)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
            db.Add("eventPayloads", new PayloadRow("a", 1, "P", "E", "F", "chosen"))
        );
        var rows = Fixture.Query(
            $"select FieldValue from #dotnet.eventPayloads(r'{path}','{provider}','{evt}','{field}')"
        );
        Assert.AreEqual(expected, rows.Length);
        if (expected == 1)
            Assert.AreEqual("chosen", rows.Single()[0]);
    }

    [DataTestMethod]
    [DataRow("threads()")]
    [DataRow("eventPayloads('a','b')")]
    [DataRow("retentionPath(r'@')")]
    public void InvalidArguments(string invocation)
    {
        using var f = new Fixture();
        var path = f.Index(HeapTests.Populate);
        var ex = Assert.ThrowsException<Musoq.Evaluator.Exceptions.QueryExecutionException>(() =>
            Fixture.Query("select * from #dotnet." + invocation.Replace("@", path))
        );
        StringAssert.Contains(ex.Message, "MQ7010");
    }

    [TestMethod]
    public void InvalidAddressType()
    {
        var ex = Assert.ThrowsException<Musoq.Converter.Exceptions.MusoqQueryException>(() =>
            Fixture.Query("select * from #dotnet.retentionPath('a','bad')")
        );
        StringAssert.Contains(ex.Message, "MQ3088");
    }

    [DataTestMethod]
    [DataRow(true, "threads")]
    [DataRow(false, "objects")]
    public void WrongArtifact(bool heap, string table)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            if (heap)
                HeapTests.Populate(db);
        });
        var ex = Assert.ThrowsException<Musoq.Evaluator.Exceptions.QueryExecutionException>(() =>
            Fixture.Query($"select * from #dotnet.{table}(r'{path}')")
        );
        StringAssert.Contains(ex.Message, "DOTNET.ArtifactKind");
    }

    [DataTestMethod]
    [DataRow(0, 0)]
    [DataRow(512, 512)]
    [DataRow(513, 513)]
    public void ChunkBoundaries(int count, int expected)
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            for (int i = 0; i < count; i++)
                db.Add("threads", new ThreadRow("a", 1, i));
        });
        var rows = Fixture.Query($"select ThreadId from #dotnet.threads(r'{path}')");
        CollectionAssert.AreEquivalent(
            Enumerable.Range(0, expected).ToArray(),
            rows.Select(r => (int)r[0]).ToArray()
        );
    }
}
