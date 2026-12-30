#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Musoq.DataSources.SeparatedValues.Components.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.Converter;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Schema;
using Musoq.Schema.Optimization;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Execution;

[TestClass]
[DoNotParallelize]
public sealed class SeparatedValuesQueryRowInspectionTests
{
    private static readonly ILoggerResolver LoggerResolver = new NullLoggerResolver();
    private static readonly CompilationOptions CompilationOptions = new(
        ParallelizationMode.Full,
        usePrimitiveTypeValidation: true);

    [TestMethod]
    public void CompileForInspection_WhenEnabledAndExact_EmitsTypedQueryRowReads()
    {
        WithCsv("Name,Team,Age\nAda,A,36\n", path =>
        {
            var code = Inspect(
                $"select d.Name, d.Age from separatedvalues.comma('{QueryPath(path)}', true, 0) d " +
                "where d.Age >= 30 order by d.Age, d.Name skip 0 take 2").GeneratedCSharpCode;

            StringAssert.Contains(code, "QuerySourceInvocation<");
            StringAssert.Contains(code, "IQueryRowMaterializer<");
            StringAssert.Contains(code, "Read<long?>(0)");
            StringAssert.Contains(code, "Read<string>(1)");
            Assert.IsFalse(code.Contains("GetRowSource<object", StringComparison.Ordinal));
        });
    }

    [TestMethod]
    public void CompileForInspection_WhenNativeTransferIsUnavailable_RejectsErasedRows()
    {
        WithCsv("Name,Age\nAda,36\n", path =>
            AssertNativeTransferDiagnostic(() => Inspect(
                $"select d.Name, d.Age from separatedvalues.comma('{QueryPath(path)}', true, 0) d",
                new ForcedLegacySchemaProvider())));
    }

    [TestMethod]
    public void CompiledQuery_WhenNativeTransferIsUnavailable_RejectsBeforeExecution()
    {
        WithCsv("Name,Age\nAda,36\n", path =>
        {
            AssertNativeTransferDiagnostic(() => InstanceCreatorHelpers.CompileForExecution(
                $"select d.Name from separatedvalues.comma('{QueryPath(path)}', true, 0) d",
                $"SeparatedValuesForbiddenLegacy_{Guid.NewGuid():N}",
                new ForcedLegacySchemaProvider(),
                EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables()));
        });
    }

    private static void AssertNativeTransferDiagnostic(Action compile)
    {
        var exception = Assert.Throws<Converter.Exceptions.MusoqQueryException>(compile);
        Assert.AreEqual(Abstractions.Diagnostics.DiagnosticCode.MQ3071_SourceContractError, exception.PrimaryEnvelope.Code);
        StringAssert.Contains(exception.Message, "native QueryScopedRows transfer");
        StringAssert.Contains(exception.Message, "QueryScopedContractMissingTransfer");
    }

    [TestMethod]
    public void CompileForInspection_WhenTableIsCoupled_EmitsTypedTableShape()
    {
        WithCsv("Name,Amount\nAda,12\n", path =>
        {
            var query =
                "table CsvShape { Name: string, Amount: int };" +
                "couple separatedvalues.comma with table CsvShape as Rows;" +
                $"select Name, Amount from Rows('{QueryPath(path)}', true, 0)";
            var code = Inspect(query).GeneratedCSharpCode;

            StringAssert.Contains(code, "QuerySourceInvocation<");
            StringAssert.Contains(code, "Read<string>(0)");
            StringAssert.Contains(code, "Read<int?>(1)");
        });
    }

    [TestMethod]
    public void CompileForInspection_WhenCapabilityChanges_DoesNotCrossContaminateCachedRouting()
    {
        WithCsv("Name,Age\nAda,36\n", path =>
        {
            var query = $"select d.Name from separatedvalues.comma('{QueryPath(path)}', true, 0) d";

            var enabledFirst = Inspect(query).GeneratedCSharpCode;
            AssertNativeTransferDiagnostic(() => Inspect(query, new ForcedLegacySchemaProvider()));
            var enabledAgain = Inspect(query).GeneratedCSharpCode;

            StringAssert.Contains(enabledFirst, "QuerySourceInvocation<");
            StringAssert.Contains(enabledAgain, "QuerySourceInvocation<");
        });
    }

    [TestMethod]
    public void CompileForInspection_WhenDescriptorDoesNotAdvertiseUsableMetadata_RejectsErasedRows()
    {
        WithCsv("Payload\nvalue\n", path => AssertNativeTransferDiagnostic(() => Inspect(
            $"select d.Payload from separatedvalues.comma('{QueryPath(path)}', true, 0) d",
            new ForcedLegacySchemaProvider())));
    }

    [TestMethod]
    public void CompileForInspection_SelectsStructForScanLocalAndClassForEscapingJoinRows()
    {
        WithCsv("Name,Age\nAda,36\nGrace,41\n", path =>
        {
            var source = $"separatedvalues.comma('{QueryPath(path)}', true, 0)";
            var scanCode = Inspect(
                $"select d.Name from {source} d where d.Age > 0").GeneratedCSharpCode;
            var joinCode = Inspect(
                $"select l.Name, r.Name from {source} l inner join {source} r on l.Age = r.Age").GeneratedCSharpCode;

            StringAssert.Contains(scanCode, "private readonly struct QueryRow_");
            StringAssert.Contains(joinCode, "private sealed class QueryRow_");
        });
    }

    [TestMethod]
    [DataRow("", 1)]
    [DataRow("group by d.Area", 2)]
    [DataRow("group by d.Area, d.Product", 3)]
    public void PartitionConsumer_CompiledDecimalAggregatesMatchSequentialResults(string groups, int count)
    {
        WithCsv("Area,Product,Amount\nŁódź,Tea,10.25\nParis,Coffee,3.55\nŁódź,Tea,-1.05\nŁódź,Juice,7.40", path =>
        {
            var sql = "table Sales { Area: string, Product: string, Amount: decimal }; " +
                      "couple separatedvalues.comma with table Sales as Purchases; " +
                      "select Min(d.Amount), Avg(d.Amount), Max(d.Amount), Sum(d.Amount), Count(*) " +
                      $"from Purchases('{QueryPath(path)}', true, 0) d {groups}";
            StringAssert.Contains(Inspect(sql).ExecutionPlanText, "PartitionedAggregate");
            var serial = ProfileSales(sql, "1");
            var parallel = ProfileSales(sql, "3");
            Assert.AreEqual(count, parallel.Length);
            CollectionAssert.AreEqual(serial, parallel);
        });
    }

    [TestMethod]
    public void PartitionConsumer_MixedScaleDecimalReplaysWithoutLosingPrecision()
    {
        WithCsv("Area,Amount\nEast,10000000000000000000000000000\n" +
                "East,-10000000000000000000000000000\nEast,0.1\nWest,0.2\n", path =>
        {
            var sql = "table Sales { Area: string, Amount: decimal }; " +
                      "couple separatedvalues.comma with table Sales as Purchases; " +
                      $"select d.Area, Sum(d.Amount), Avg(d.Amount), Count(*) from Purchases('{QueryPath(path)}', true, 0) d " +
                      "group by d.Area";
            var serial = ProfileSales(sql, "1");
            var parallel = ProfileSales(sql, "3", SeparatedValuesDiagnostics.ReplayedBlocks);
            CollectionAssert.AreEqual(serial, parallel);
            Assert.AreEqual($"East|{0.1m}|{0.1m / 3m}|3", parallel[0]);
        });
    }

    private static string[] ProfileSales(
        string sql, string degree, string metric = SeparatedValuesDiagnostics.CommittedBlocks)
    {
        var result = InstanceCreator.Profile(
            sql, $"Sales_{Guid.NewGuid():N}", new CsvSchemaProvider(), LoggerResolver,
            new CompilationOptions(ParallelizationMode.Full, usePrimitiveTypeValidation: true,
                maxDegreeOfParallelismOverride: 3, sourceRuntimeSettingsResolver: new ScanSettings(degree)));
        var rows = result.Rows.Select(row =>
            string.Join("|", Enumerable.Range(0, row.Count).Select(index => row.ReadValue(index)))).ToArray();
        var profile = result.Profile.Sources.Single();
        Assert.AreEqual(4L, profile.RowsRead);
        profile.Metrics.TryGetValue(metric, out var blocks);
        Assert.AreEqual(degree != "1", blocks > 0);
        return rows;
    }

    private sealed class ScanSettings(string degree) : ISourceRuntimeSettingsResolver
    {
        public IReadOnlyDictionary<string, string> Resolve(SourceRuntimeSettingsResolutionRequest request) =>
            new Dictionary<string, string> { ["separatedvalues.max_parallelism"] = degree };
    }

    private static QueryInspectionResult Inspect(string query)
    {
        return Inspect(query, new CsvSchemaProvider());
    }

    private static QueryInspectionResult Inspect(string query, ISchemaProvider provider)
    {
        return InstanceCreator.CompileForInspection(
            query,
            $"SeparatedValuesInspection_{Guid.NewGuid():N}",
            provider,
            LoggerResolver,
            CompilationOptions);
    }

    private static string QueryPath(string path)
    {
        return Path.GetFullPath(path)
            .Replace('\\', '/')
            .Replace("'", "''", StringComparison.Ordinal);
    }

    private static void WithCsv(string contents, Action<string> assertion)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-query-inspection-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, contents, new UTF8Encoding(false, true));
        try
        {
            assertion(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class NullLoggerResolver : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;

        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }

    private sealed class ForcedLegacySchemaProvider : ISchemaProvider
    {
        public ISchema GetSchema(string schema) => new ForcedLegacySeparatedValuesSchema();
    }

    private sealed class ForcedLegacySeparatedValuesSchema : SeparatedValuesSchema
    {
        public ForcedLegacySeparatedValuesSchema()
            : base()
        {
        }

        public override SourceDescriptor DescribeSource(
            string name,
            SourceDescribeContext context,
            params object?[] parameters)
        {
            return base.DescribeSource(name, context, parameters) with
            {
                TransferCapabilities = SourceTransferCapabilities.None
            };
        }
    }

}
