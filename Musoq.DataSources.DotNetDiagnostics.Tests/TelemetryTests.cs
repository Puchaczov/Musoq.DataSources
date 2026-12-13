using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.Schema;
using Musoq.Schema.Diagnostics;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.DotNetDiagnostics.Tests;

[TestClass]
public sealed class TelemetryTests
{
    private sealed class Sink : ISourceDiagnosticsSink
    {
        public Dictionary<string, long> Metrics { get; } = new();

        public void AddMetric(string key, long value) => Metrics[key] = value;

        public void AddRowsProduced(long count) { }

        public void AddBytesRead(long bytes) { }

        public IDisposable Measure(string name, SourceDiagnosticOperation operation) =>
            new MemoryStream();
    }

    [TestMethod]
    public void ReportsRelevantWarningsWithoutIndexText()
    {
        using var f = new Fixture();
        var path = f.Index(db =>
        {
            db.Add("diagnostics", new DiagnosticRow("threads", "private message"));
            db.Add("diagnostics", new DiagnosticRow("jit", "unrelated"));
            db.Add("threads", new ThreadRow("a", 1, 2));
        });
        var sink = new Sink();
        var warnings = new List<DataSourceDiagnostic>();
        var context = new SourceExecutionContext(
            "query",
            SourceExecutionPlan.Empty(new SourceIdentity("dotnet", "dotnet", "a", "threads")),
            default,
            [],
            new Dictionary<string, string>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            sourceDiagnostics: new SourceDiagnostics(sink)
        )
        {
            WarningReporter = warnings.Add,
        };
        var args = SourceArguments.Create(path, SourceArguments.Empty);
        var schema = new DotNetSchema();
        Assert.ThrowsException<ArgumentException>(() =>
            schema.GetRowSource<ProcessRow, SourceArguments<string, EmptySourceArguments>>(
                "threads",
                context,
                args
            )
        );
        var source = schema.GetRowSource<ThreadRow, SourceArguments<string, EmptySourceArguments>>(
            "threads",
            context,
            args
        );
        Assert.AreEqual(1, source.Chunks.Sum(chunk => chunk.Count));
        Assert.AreEqual(1L, sink.Metrics["DotNet.RowsEmitted"]);
        Assert.AreEqual(1L, sink.Metrics["DotNet.IndexReads"]);
        Assert.AreEqual(0L, sink.Metrics["DotNet.DecodedRows"]);
        Assert.IsFalse(warnings.Single().Message.Contains("private"));
    }
}
