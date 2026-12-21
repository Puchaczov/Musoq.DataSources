using System;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.FlatFile;
using Musoq.DataSources.Tests.Common;
using Musoq.Runtime;

namespace Musoq.Schema.FlatFile.Tests;

[TestClass]
public class FlatFileTests
{
    static FlatFileTests()
    {
        Culture.ApplyWithDefaultCulture();
    }

    [TestMethod]
    public void HasSelectedAllLinesTest()
    {
        var query = @"select LineNumber, Line from FlatFile.file('./TestMultilineFile.txt')";

        using var vm = CreateAndRunVirtualMachine(query);
        var tableStream = vm.Run();
        var table = tableStream.ToList();

        Assert.AreEqual(2, tableStream.Columns.Count());
        Assert.AreEqual("LineNumber", tableStream.Columns.ElementAt(0).ColumnName);
        Assert.AreEqual(typeof(int), tableStream.Columns.ElementAt(0).ColumnType);
        Assert.AreEqual("Line", tableStream.Columns.ElementAt(1).ColumnName);
        Assert.AreEqual(typeof(string), tableStream.Columns.ElementAt(1).ColumnType);

        Assert.IsTrue(table.Count == 6, "Table should have 6 entries");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 1 &&
            (string)row.ReadValues()[1] == string.Empty
        ), "First entry should be 1 with empty string");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 2 &&
            (string)row.ReadValues()[1] == "line 2"
        ), "Second entry should be 2 with 'line 2'");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 3 &&
            (string)row.ReadValues()[1] == "line3"
        ), "Third entry should be 3 with 'line3'");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 4 &&
            (string)row.ReadValues()[1] == "line"
        ), "Fourth entry should be 4 with 'line'");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 5 &&
            (string)row.ReadValues()[1] == string.Empty
        ), "Fifth entry should be 5 with empty string");

        Assert.IsTrue(table.Any(row =>
            (int)row.ReadValues()[0] == 6 &&
            (string)row.ReadValues()[1] == "linexx"
        ), "Sixth entry should be 6 with 'linexx'");
    }

    [TestMethod]
    public void FlatFileSource_CancelledLoadTest()
    {
        var mockLogger = new Mock<ILogger>();
        var endWorkTokenSource = new CancellationTokenSource();
        endWorkTokenSource.Cancel();
        var schema = new FlatFileSource("./TestMultilineFile.txt",
            RuntimeV2TestContexts.CreateExecutionContext(endWorkTokenSource.Token, logger: mockLogger.Object));

        var fires = schema.Chunks.SelectMany(chunk => chunk).Count();

        Assert.AreEqual(0, fires);
    }

    [TestMethod]
    public void FlatFileSource_FullLoadTest()
    {
        var mockLogger = new Mock<ILogger>();
        var capture = new DataSourceProgressCapture();
        var schema = new FlatFileSource("./TestMultilineFile.txt",
            RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                logger: mockLogger.Object,
                dataSourceProgressCallback: capture.Handler));

        var fires = schema.Chunks.SelectMany(chunk => chunk).Count();

        Assert.AreEqual(6, fires);
        Assert.AreEqual(1, capture.For("flatfile", DataSourcePhase.Begin).Count);
        Assert.AreEqual(6L, capture.For("flatfile", DataSourcePhase.RowsRead).Single().RowsProcessed);
        Assert.AreEqual(6L, capture.For("flatfile", DataSourcePhase.End).Single().RowsProcessed);
    }

    private CompiledQuery CreateAndRunVirtualMachine(string script)
    {
        return InstanceCreatorHelpers.CompileForExecution(script, Guid.NewGuid().ToString(),
            new FlatFileSchemaProvider(), EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }
}
