#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.Converter;
using Musoq.DataSources.Structured;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Planning;

[TestClass]
public class SeparatedValuesBoundedInferenceTests
{
    [TestMethod]
    public void InferenceOptions_DefaultToOneMiB4096RowsAndTenMilliseconds()
    {
        var options = SeparatedValuesInferenceOptions.From(new Dictionary<string, string>());

        Assert.AreEqual(1024L * 1024L, options.MaximumBytes);
        Assert.AreEqual(4096, options.MaximumRows);
        Assert.AreEqual(TimeSpan.FromMilliseconds(10), options.MaximumTime);
    }

    [TestMethod]
    public void DynamicResolution_StopsAtConfiguredRowLimit()
    {
        WithCsv("Value\n1\n2\n3\n4\n", path =>
        {
            var plan = Plan(path, null, MaximumRows(2));
            var contract = SeparatedValuesSourceContract.From(plan);

            Assert.AreEqual(SeparatedValuesSchemaResolutionMode.Sampled, contract.Mode);
            Assert.AreEqual(2L, contract.InspectedRows);
            Assert.IsFalse(contract.HasExactCardinality);
            Assert.IsTrue(contract.InspectedBytes <= SeparatedValuesInferenceOptions.DefaultMaximumBytes);
            Assert.AreEqual(typeof(long?), contract.Snapshot.Columns.Single().ClrType);
        });
    }

    [TestMethod]
    public void DynamicResolution_WhenCompleteFirstRecordExceedsByteBudget_FailsClearly()
    {
        var contents = new string('H', 1024 * 1024) + "\n1\n";
        WithCsv(contents, path =>
        {
            var settings = MaximumRows(4096);
            settings[SeparatedValuesInferenceOptions.MaximumBytesSettingName] = (128 * 1024 + 8).ToString();

            var exception = Assert.ThrowsExactly<InvalidDataException>(() => Plan(path, null, settings));

            StringAssert.Contains(exception.Message, "bounded budget");
            StringAssert.Contains(exception.Message, SeparatedValuesInferenceOptions.MaximumBytesSettingName);
        });
    }

    [TestMethod]
    [DataRow("Id\n1\n2\n", true, 0, false)]
    [DataRow("\"Id\",\"Name\"\r\n\"1\",\"a\r\nb\"\r\n\"2\",\"c\"\r\n", true, 0, false)]
    [DataRow("\uFEFFpreamble\nId\n\n# comment\n1\n2\n", true, 1, true)]
    [DataRow("Id\r\n\r\n# comment\r\n1\r\n2\r\n", true, 0, true)]
    [DataRow("1\n2\n", false, 0, false)]
    public void DynamicResolution_DeadlineAfterInitialRead_InspectsOneBufferedRow(
        string contents, bool hasHeader, int skipLines, bool skipComments)
    {
        WithCsv(contents, path =>
        {
            var settings = new Dictionary<string, string>();
            if (skipComments)
                settings[SeparatedValuesDialect.CommentPrefixSettingName] = "#";
            var request = new SeparatedValuesSchemaResolutionRequest(
                path, ",", hasHeader, skipLines, [], settings, CancellationToken.None,
                SeparatedValuesDialect.FromRuntimeSettings((byte)',', settings));
            var resolver = new BoundedSeparatedValuesSchemaResolver(new ColdStartClock());

            var cold = resolver.Resolve(request);
            var warm = resolver.Resolve(request);

            Assert.AreEqual(1L, cold.InspectedRows);
            Assert.IsFalse(cold.HasExactCardinality);
            Assert.AreEqual(2L, warm.InspectedRows);
            Assert.AreEqual(hasHeader ? "Id" : "Column1", cold.Snapshot.Columns[0].Name);
            Assert.AreEqual(typeof(long?), cold.ColumnTypes[0]);
            CollectionAssert.AreEqual(warm.ColumnTypes.ToArray(), cold.ColumnTypes.ToArray());
            Assert.AreEqual(warm.DataStartOffset, cold.DataStartOffset);
        });
    }

    [TestMethod]
    [DataRow("Id\n", true)]
    [DataRow("Id\n\n", true)]
    [DataRow("", false)]
    public void DynamicResolution_DeadlineAfterInitialRead_RecognizesEmptyInput(string contents, bool hasHeader)
    {
        WithCsv(contents, path =>
        {
            var resolver = new BoundedSeparatedValuesSchemaResolver(new ColdStartClock());
            var contract = resolver.Resolve(new SeparatedValuesSchemaResolutionRequest(
                path, ",", hasHeader, 0, [], new Dictionary<string, string>(), CancellationToken.None));

            Assert.IsTrue(contract.HasExactCardinality);
            Assert.AreEqual(0L, contract.InspectedRows);
            if (hasHeader)
                Assert.AreEqual(typeof(string), contract.ColumnTypes.Single());
            else
                Assert.IsTrue(contract.ColumnTypes.IsEmpty);
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DynamicResolution_DeadlineBeforeFirstRecordFits_FailsWithoutRefilling(bool hasHeader)
    {
        var contents = (hasHeader ? "Id\n" : "") + new string('1', 128 * 1024) + "\n";
        WithCsv(contents, path =>
        {
            var resolver = new BoundedSeparatedValuesSchemaResolver(new ColdStartClock());
            var error = Assert.ThrowsExactly<InvalidDataException>(() =>
                resolver.Resolve(new SeparatedValuesSchemaResolutionRequest(
                    path, ",", hasHeader, 0, [], new Dictionary<string, string>(), CancellationToken.None)));

            StringAssert.Contains(error.Message, "bounded budget");
            StringAssert.Contains(error.Message, "first record");
        });
    }

    [TestMethod]
    public void Count_ColdCompilationAndWarmStrictLoad_ReuseNumericBinding()
    {
        WithCsv("Id\n" + string.Concat(Enumerable.Repeat("123\n", 100_000)), path =>
        {
            var modules = new SeparatedValuesPipelineModules(
                new BoundedSeparatedValuesSchemaResolver(new ColdStartClock()), new SeparatedValuesScanPipeline());
            var provider = new Mock<ISchemaProvider>();
            provider.Setup(p => p.GetSchema(It.IsAny<string>())).Returns(() => new SeparatedValuesSchema(modules));
            var logger = new Mock<ILoggerResolver> { DefaultValue = DefaultValue.Mock }.Object;
            var literal = path.Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
            var sql = $"SELECT COUNT(s.Id) AS N FROM separatedvalues.comma('{literal}', true, 0) s";

            var compiled = InstanceCreator.CompileArtifactWithDiagnostics(
                sql, $"CsvColdStart_{Guid.NewGuid():N}", provider.Object, logger);
            Assert.IsTrue(compiled.Succeeded, string.Join(Environment.NewLine, compiled.Diagnostics));
            var loaded = InstanceCreator.CreateExecutableFromArtifactWithDiagnostics(
                sql, compiled.Artifact!, provider.Object, logger,
                new CompiledQueryArtifactLoadOptions { ValidationMode = CompiledQueryArtifactValidationMode.StrictGeneratedCodeHash });
            using var executable = loaded.CompiledQuery;
            Assert.IsTrue(loaded.Succeeded, string.Join(Environment.NewLine, loaded.Diagnostics));
            using var rows = executable!.Run();
            Assert.AreEqual(100_000L, rows.Single().GetValue<long>(0));
        });
    }

    [TestMethod]
    [DataRow("Value\n123\r\n", 6)]
    [DataRow("Value\n123\r\n", 8)]
    [DataRow("Value\n123\r\n", 10)]
    [DataRow("Value\n\"123\"\r\n", 9)]
    public void DynamicResolution_ByteLimitBeforeCompleteFirstDataRow_FailsClearly(string contents, int sampleBytes)
    {
        WithCsv(contents, path =>
        {
            // Fingerprinting charges the entire small file before the sample is read.
            var settings = GenerousSettings();
            settings[SeparatedValuesInferenceOptions.MaximumBytesSettingName] =
                (Encoding.UTF8.GetByteCount(contents) + sampleBytes).ToString();

            var error = Assert.ThrowsExactly<InvalidDataException>(() => Plan(path, null, settings));

            StringAssert.Contains(error.Message, "bounded budget");
            StringAssert.Contains(error.Message, "first record");
        });
    }

    [TestMethod]
    [DataRow("preamble\r\nValue\r\n1\r\n", 9, 1, "preamble")]
    [DataRow("Value\r\n1\r\n", 6, 0, "header")]
    [DataRow("Value\r\n# skip\r\n1\r\n", 14, 0, "first record")]
    public void DynamicResolution_ByteLimitWithinCrLf_ReportsTheIncompleteStage(
        string contents, int sampleBytes, int skipLines, string expectedStage)
    {
        WithCsv(contents, path =>
        {
            var settings = GenerousSettings();
            settings[SeparatedValuesDialect.CommentPrefixSettingName] = "#";
            settings[SeparatedValuesInferenceOptions.MaximumBytesSettingName] =
                (Encoding.UTF8.GetByteCount(contents) + sampleBytes).ToString();
            var request = new SeparatedValuesSchemaResolutionRequest(
                path, ",", true, skipLines, [], settings, CancellationToken.None,
                SeparatedValuesDialect.FromRuntimeSettings((byte)',', settings));

            var error = Assert.ThrowsExactly<InvalidDataException>(() =>
                new BoundedSeparatedValuesSchemaResolver().Resolve(request));

            StringAssert.Contains(error.Message, "bounded budget");
            StringAssert.Contains(error.Message, expectedStage);
        });
    }

    [TestMethod]
    public void DynamicResolution_ByteLimitWithinSecondRow_KeepsCompleteFirstRow()
    {
        const string contents = "Value\n1\ntext\r\n";
        WithCsv(contents, path =>
        {
            var settings = GenerousSettings();
            settings[SeparatedValuesInferenceOptions.MaximumBytesSettingName] = (2 * contents.Length - 1).ToString();
            var contract = SeparatedValuesSourceContract.From(Plan(path, null, settings));

            Assert.AreEqual(1L, contract.InspectedRows);
            Assert.AreEqual(typeof(long?), contract.ColumnTypes.Single());
            Assert.IsFalse(contract.HasExactCardinality);
        });
    }

    [TestMethod]
    public void InferenceReader_WhenDeadlineHasElapsed_DoesNotIssueAnotherRead()
    {
        WithCsv("Value\n1\n", path =>
        {
            using var reader = new SeparatedValuesUtf8Reader(
                path,
                (byte)',',
                0,
                64 * 1024,
                SeparatedValuesInferenceOptions.DefaultMaximumBytes,
                Stopwatch.GetTimestamp() - 1,
                CancellationToken.None);

            reader.Prepare();

            Assert.IsTrue(reader.BudgetExhausted);
            Assert.AreEqual(0L, reader.BytesRead);
            Assert.IsFalse(reader.TryRead(out _));
        });
    }

    [TestMethod]
    public void ConcreteColumns_AreAuthoritativeWithoutSamplingDataRows()
    {
        WithCsv("When,Payload\nnot-a-date,ignored\n", path =>
        {
            var resolver = new BoundedSeparatedValuesSchemaResolver();
            ISchemaColumn[] declared = [new SchemaColumn("When", 0, typeof(DateTime))];

            var contract = resolver.Resolve(new SeparatedValuesSchemaResolutionRequest(
                path,
                ",",
                true,
                0,
                declared,
                GenerousSettings(),
                CancellationToken.None));

            Assert.AreEqual(SeparatedValuesSchemaResolutionMode.Declared, contract.Mode);
            Assert.AreEqual(0L, contract.InspectedRows);
            Assert.IsFalse(contract.HasExactCardinality);
            Assert.AreEqual(2, contract.Snapshot.Columns.Length);
            Assert.AreEqual(typeof(DateTime), contract.ColumnTypes[0]);
            Assert.AreEqual(typeof(string), contract.ColumnTypes[1]);
        });
    }

    [TestMethod]
    public void SampledTypeDrift_FailsWithExactRowAndColumn()
    {
        WithCsv("Value\n1\n2\nnot-a-number\n", path =>
        {
            var plan = Plan(path, null, MaximumRows(1));
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(long?))],
                executionPlan: plan);
            var source = SeparatedValuesNativeTestSource.Create<long?>(path, ",", true, 0, context);

            var exception = Assert.ThrowsExactly<FormatException>(() =>
                source.Chunks.SelectMany(chunk => chunk).ToArray());

            StringAssert.Contains(exception.Message, "row 3");
            StringAssert.Contains(exception.Message, "column 'Value'");
            StringAssert.Contains(exception.Message, "not-a-number");
        });
    }

    [TestMethod]
    public void HeaderlessWidthDrift_AfterTheSample_FailsExplicitly()
    {
        WithCsv("1,2\n3,4,5\n", path =>
        {
            var settings = MaximumRows(1);
            var request = new SourcePlanRequest
            {
                Identity = SourceIdentity.Empty,
                RequiredColumns = [new SourceColumnRef("Column1")],
                SourceRuntimeSettings = settings,
                Predicate = null,
                OrderBy = [],
                Skip = null,
                Take = null
            };
            var plan = new SeparatedValuesSchema()
                .TryPlanSource("comma", request, path, false, 0)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Column1", 0, typeof(long?))],
                executionPlan: plan);

            var exception = Assert.ThrowsExactly<StructuredSchemaDriftException>(() =>
                SeparatedValuesNativeTestSource.Create<long?>(path, ",", false, 0, context)
                    .Chunks
                    .SelectMany(chunk => chunk)
                    .ToArray());

            StringAssert.Contains(exception.Message, "row 2");
            StringAssert.Contains(exception.Message, "more than the bound 2 columns");
        });
    }

    [TestMethod]
    public void DeclaredContract_WithTake_DoesNotValidateUnconsumedTail()
    {
        WithCsv("Value\n1\nnot-a-number\n", path =>
        {
            var schema = new SeparatedValuesSchema();
            var metadata = new SourceMetadataContext(
                "declared-take",
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(long))],
                GenerousSettings(),
                new Mock<ILogger>().Object);
            _ = schema.DescribeSource(
                "comma",
                new SourceDescribeContext(SourceIdentity.Empty, metadata),
                path,
                true,
                0);
            var plan = schema.TryPlanSource(
                    "comma",
                    Request(1, GenerousSettings()),
                    path,
                    true,
                    0)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(long))],
                executionPlan: plan);

            var rows = SeparatedValuesNativeTestSource.Create<long>(path, ",", true, 0, context)
                .Chunks
                .SelectMany(chunk => chunk)
                .ToArray();

            Assert.AreEqual(1, rows.Length);
            Assert.AreEqual(1L, rows[0].Item0);
        });
    }

    [TestMethod]
    public void DeclaredContract_WithTake_DoesNotParseMalformedUnconsumedRecord()
    {
        WithCsv("Value\nfirst\nbad\"quote\n", path =>
        {
            var schema = new SeparatedValuesSchema();
            var metadata = new SourceMetadataContext(
                "declared-grammar-take",
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(string))],
                GenerousSettings(),
                new Mock<ILogger>().Object);
            _ = schema.DescribeSource(
                "comma",
                new SourceDescribeContext(SourceIdentity.Empty, metadata),
                path,
                true,
                0);
            var plan = schema.TryPlanSource(
                    "comma",
                    Request(1, GenerousSettings()),
                    path,
                    true,
                    0)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(string))],
                executionPlan: plan);

            var rows = SeparatedValuesNativeTestSource.Create<string>(path, ",", true, 0, context)
                .Chunks
                .SelectMany(chunk => chunk)
                .ToArray();

            Assert.AreEqual(1, rows.Length);
            Assert.AreEqual("first", rows[0].Item0);
        });
    }

    private sealed class ColdStartClock : TimeProvider
    {
        private int _calls;
        public override long TimestampFrequency => 1000;

        // Start, pre-open check and initial buffer fill happen at 0 ms. The first
        // sampling check sees the deadline. Subsequent resolutions start at 10 ms.
        public override long GetTimestamp() => _calls++ < 3 ? 0 : 10;
    }

    private static SourceExecutionPlan Plan(
        string path,
        long? take,
        IReadOnlyDictionary<string, string> settings)
    {
        return new SeparatedValuesSchema()
            .TryPlanSource("comma", Request(take, settings), path, true, 0)
            .ExecutionPlan;
    }

    private static SourcePlanRequest Request(
        long? take,
        IReadOnlyDictionary<string, string> settings)
    {
        return new SourcePlanRequest
        {
            Identity = SourceIdentity.Empty,
            RequiredColumns = [new SourceColumnRef("Value")],
            SourceRuntimeSettings = settings,
            Predicate = null,
            OrderBy = [],
            Skip = null,
            Take = take
        };
    }

    private static Dictionary<string, string> MaximumRows(int rows)
    {
        var settings = GenerousSettings();
        settings[SeparatedValuesInferenceOptions.MaximumRowsSettingName] = rows.ToString();
        return settings;
    }

    private static Dictionary<string, string> GenerousSettings()
    {
        return new Dictionary<string, string>
        {
            [SeparatedValuesInferenceOptions.MaximumBytesSettingName] =
                SeparatedValuesInferenceOptions.DefaultMaximumBytes.ToString(),
            [SeparatedValuesInferenceOptions.MaximumRowsSettingName] =
                SeparatedValuesInferenceOptions.DefaultMaximumRows.ToString(),
            [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000"
        };
    }

    private static void WithCsv(string contents, Action<string> assertion)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-csv-bounded-{Guid.NewGuid():N}.csv");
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
}
