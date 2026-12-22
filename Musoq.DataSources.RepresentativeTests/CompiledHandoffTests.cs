using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Converter;
using Musoq.DataSources.RepresentativeTests.Components;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime.Exceptions;
using Musoq.Schema.Diagnostics;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

public sealed partial class Core18ExecutionTests
{
    [TestMethod]
    public void CsvArtifactRebindsWithFreshProvider()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "Id,Flag,Payload\n1,0,a\n2,1,b\n3,1,c\n");
            var sql = $"select c.Id from separatedvalues.comma('{path.Replace('\\', '/')}', true, 0) c where c.Flag = 1l skip 1 take 1";
            var logger = new SilentLogger();
            var options = new CompilationOptions();
            var artifact = InstanceCreator.CompileArtifactWithDiagnostics(sql, Guid.NewGuid().ToString(),
                new RepresentativeSchemaProvider(), logger, options);
            Assert.IsTrue(artifact.Succeeded, string.Join("\n", artifact.Diagnostics));
            var trace = new ScanTrace();
            var loaded = InstanceCreator.CreateExecutableFromArtifactWithDiagnostics(sql, artifact.Artifact!,
                trace.Provider, logger, options);
            Assert.IsTrue(loaded.Succeeded, string.Join("\n", loaded.Diagnostics));
            using var query = loaded.CompiledQuery!;
            Assert.AreEqual(3L, query.Run().Single().GetValue<long?>(0));
            Assert.IsTrue(trace.Delivered["c"].Properties.ContainsKey("SeparatedValuesStructuredLayout"));
            File.WriteAllText(path, "Flag,Payload,Id\n1,x,5\n1,y,8\n");
            AssertDrift(() => query.Run().ToArray());
            using var fresh = InstanceCreatorHelpers.CompileWithoutSettings(sql, new RepresentativeSchemaProvider());
            Assert.AreEqual(8L, fresh.Run().Single().GetValue<long?>(0));
        }
        finally { File.Delete(path); }
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void JsonSlotDriftIsRejected(bool omitLayout)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """[{"Id":1,"Unused":true}]""");
            var trace = new ScanTrace { OmitJsonLayout = omitLayout };
            var sql = $"select j.Id from json.file('{path.Replace('\\','/')}') j";
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, trace.Provider);
            Assert.AreEqual(1L, query.Run().Single().GetValue<long>(0));
            Assert.AreEqual(!omitLayout, trace.Check("j").Properties.ContainsKey("JsonStructuredLayout"));
            File.WriteAllText(path, """[{"Id":"12","Unused":true}]""");
            if (!omitLayout)
                AssertDrift(() => query.Run().ToArray());
            else
            {
                // With no binding to compare, the typed reader must still reject a string in an Int64 slot.
                var failure = Assert.Throws<QueryExecutionException>(() => query.Run().ToArray());
                Assert.AreEqual(Abstractions.Diagnostics.DiagnosticCode.MQ7011_DataSourceReadFailed, failure.Envelope!.Code);
                Exception? cause = failure;
                while (cause != null && cause is not FormatException) cause = cause.InnerException;
                Assert.IsNotNull(cause);
                StringAssert.Contains(cause.Message, "Id");
            }
            using var fresh = InstanceCreatorHelpers.CompileWithoutSettings(sql, new RepresentativeSchemaProvider());
            Assert.AreEqual("12", fresh.Run().Single().GetValue<string>(0));
        }
        finally { File.Delete(path); }
    }

    private static void AssertDrift(Action read)
    {
        var failure = Assert.Throws<QueryExecutionException>(read);
        Console.WriteLine(failure.Envelope?.Code);
        Exception? cause = failure;
        while (cause != null && cause is not DataSourceException) cause = cause.InnerException;
        Assert.IsNotNull(cause);
        StringAssert.EndsWith(((DataSourceException)cause).Report.Code, ".SchemaChanged");
    }

    [TestMethod]
    public void CrossProviderDuplicatesAndNulls()
    {
        var root = Directory.CreateTempSubdirectory("join-");
        try
        {
            var path = root.FullName.Replace('\\', '/');
            File.WriteAllText(path + "/a.csv", "Id,K\n1,2\n2,2\n3,\n4,3\n");
            File.WriteAllText(path + "/b.json", """[{"Id":5,"K":2},{"Id":6,"K":2},{"Id":7,"K":null}]""");
            var sql = $"select c.Id, j.Id from separatedvalues.comma('{path}/a.csv', true, 0) c " +
                      $"left outer join json.file('{path}/b.json') j on c.K = j.K order by c.Id, j.Id";
            var trace = new ScanTrace();
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, trace.Provider);
            var expected = new (long?, long?)[] { (1,5), (1,6), (2,5), (2,6), (3,null), (4,null) };
            for (var pass = 0; pass < 2; pass++)
            {
                var rows = query.Run();
                CollectionAssert.AreEqual(expected,
                    rows.Select(row => (row.GetValue<long?>(0), row.GetValue<long?>(1))).ToArray());
                Assert.Throws<InvalidOperationException>(() => rows.ToArray());
            }
            trace.Check("c");
            trace.Check("j");
            Assert.AreEqual(8, trace.Rows["c"]);
            Assert.AreEqual(6, trace.Rows["j"]);
            ProviderMeasurement.Profile(sql, new RepresentativeSchemaProvider());
        }
        finally { root.Delete(true); }
    }

    [DataTestMethod]
    [DataRow("1")]
    [DataRow("4")]
    public void SearchPartialReadRestartsAndReleasesFiles(string workers)
    {
        var root = Directory.CreateTempSubdirectory("search-");
        try
        {
            var path = root.FullName.Replace('\\', '/');
            for (var i = 0; i < 4; i++) File.WriteAllText($"{path}/{i}.txt", "TODO first\nTODO second\n");
            var sql = $"select s.LineNumber from search.lines('{path}', 'TODO') s";
            using var query = InstanceCreator.CompileForExecution(sql, Guid.NewGuid().ToString(),
                new RepresentativeSchemaProvider(), new SilentLogger(),
                new CompilationOptions(instrumentationMode: QueryInstrumentationMode.Full,
                    sourceRuntimeSettingsResolver: new Workers(workers)));
            var partial = query.RunWithProfile();
            Assert.AreEqual(1L, partial.Rows.First().GetValue<long>(0));
            Assert.IsTrue(partial.IsFinalized);
            Assert.IsFalse(partial.IsComplete);
            using (var stream = File.Open($"{path}/0.txt", FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.IsTrue(stream.Length > 0);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => query.Run(cancel.Token).ToArray());
            var complete = query.RunWithProfile();
            CollectionAssert.AreEquivalent(new long[] { 1, 2, 1, 2, 1, 2, 1, 2 },
                complete.Rows.Select(r => r.GetValue<long>(0)).ToArray());
            Assert.IsTrue(complete.IsComplete);
            Assert.AreEqual(8L, complete.RowCount);
            using var ordered = InstanceCreator.CompileForExecution(sql + " order by s.LineNumber desc take 1",
                Guid.NewGuid().ToString(), new RepresentativeSchemaProvider(), new SilentLogger(),
                new CompilationOptions(sourceRuntimeSettingsResolver: new Workers(workers)));
            Assert.AreEqual(2L, ordered.Run().Single().GetValue<long>(0));
        }
        finally { root.Delete(true); }
    }

    private sealed class Workers(string count) : ISourceRuntimeSettingsResolver
    {
        public IReadOnlyDictionary<string, string> Resolve(SourceRuntimeSettingsResolutionRequest request) =>
            new Dictionary<string, string> { ["search.max_parallelism"] = count };
    }
}
