using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Converter;
using Musoq.DataSources.RepresentativeTests.Components;
using Musoq.DataSources.System;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class Core18ExecutionTests
{
    private const string RangeSql = "select r.Value as Number from system.range(3l) r";

    [TestMethod]
    public async Task RecompiledArtifacts_RunWithFreshProviderInstances()
    {
        var logger = new SilentLogger();
        var options = new CompilationOptions();
        var stored = InstanceCreator.CompileArtifactWithDiagnostics(RangeSql, Guid.NewGuid().ToString(),
            new SystemSchemaProvider(), logger, options);
        Assert.IsTrue(stored.Succeeded, string.Join("\n", stored.Diagnostics));
        Assert.AreEqual("12", stored.Artifact!.ArtifactFormatVersion);
        var loaded = InstanceCreator.CreateExecutableFromArtifactWithDiagnostics(RangeSql, stored.Artifact,
            new SystemSchemaProvider(), logger, options);
        Assert.IsTrue(loaded.Succeeded, string.Join("\n", loaded.Diagnostics));
        using var executable = loaded.CompiledQuery!;
        var expected = new long[] { 0, 1, 2 };
        CollectionAssert.AreEqual(expected, executable.Run().Select(r => r.GetValue<long>(0)).ToArray());

        var typed = InstanceCreator.CompileForTypedArtifact<NumberRow>(RangeSql, Guid.NewGuid().ToString(),
            new SystemSchemaProvider(), logger);
        Assert.AreEqual(10, typed.ArtifactVersion);
        var query = InstanceCreator.LoadTypedArtifact<NumberRow>(typed, new SystemSchemaProvider(), logger);
        CollectionAssert.AreEqual(expected, query.Run().Select(row => row.Number).ToArray());
        var values = new List<long>();
        await foreach (var row in query.RunAsync()) values.Add(row.Number);
        CollectionAssert.AreEqual(expected, values);
    }

    [TestMethod]
    public void StreamingJoin_PreservesMultiplicityNullsAndSingleUse()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """[{"Id":1,"Label":"a"},{"Id":1,"Label":"b"},{"Id":2,"Label":null}]""");
            var sql = "select r.Value, d.Label from system.range(3l) r " +
                      $"left outer join json.file('{path.Replace('\\', '/')}') d on r.Value = d.Id order by r.Value, d.Label";
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new RepresentativeSchemaProvider());
            var result = query.Run();
            Assert.AreEqual(2, result.Columns.Count);
            var expected = new[] { "0:", "1:a", "1:b", "2:" };
            CollectionAssert.AreEqual(expected, result.Select(row => $"{row.ReadValue(0)}:{row.ReadValue(1)}").ToArray());
            Assert.Throws<InvalidOperationException>(() => result.ToArray());
            Assert.AreEqual(4, query.Run().Count());
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void EarlyStop_FinalizesAPartialProfileAndFullReadStartsFresh()
    {
        using var query = InstanceCreator.CompileForExecution(RangeSql, Guid.NewGuid().ToString(),
            new SystemSchemaProvider(), new SilentLogger(),
            new CompilationOptions(instrumentationMode: QueryInstrumentationMode.Full));
        var partial = query.RunWithProfile();
        Assert.AreEqual(0L, partial.Rows.First().GetValue<long>(0));
        Assert.IsTrue(partial.IsFinalized);
        Assert.IsFalse(partial.IsComplete);
        Assert.AreEqual(1L, partial.RowCount);
        var complete = query.RunWithProfile();
        Assert.AreEqual(3, complete.Rows.Count());
        Assert.IsTrue(complete.IsComplete);
        Assert.AreEqual(3L, complete.RowCount);
    }

    public sealed class NumberRow
    {
        public long Number { get; set; }
    }

    private sealed class SilentLogger : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }
}
