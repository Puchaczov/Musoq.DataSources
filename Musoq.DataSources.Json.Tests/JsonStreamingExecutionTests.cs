using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Musoq.DataSources.Structured;
using Musoq.DataSources.Tests.Common;
using Musoq.Evaluator;
using Musoq.Runtime;
using Musoq.Converter;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Json.Tests;

[TestClass]
public class JsonStreamingExecutionTests
{
    [TestMethod]
    [DataRow("1")]
    [DataRow("4")]
    public void StructuredValuesKeepTheirTextAndIdentityAcrossChunksAndOversizedRows(string parallelism)
    {
        const string repeated = """[{"city":"Łódź","escape":"\u0061"}, [], [null, 1.50e+2]]""";
        var large = "[\"" + new string('x', 16_384) + "\"]";
        var expected = Enumerable.Range(0, 5_000)
            .Select(i => i == 288 ? large : i % 3 == 2 ? $"[{i}, true]" : repeated).ToArray();
        var json = "[" + string.Join(",", expected.Select(value => $"{{\"Data\":{value}}}")) + "]";
        JsonElement[] values = [];
        WithJson(json, path =>
        {
            var plan = new JsonSchema().TryPlanSource("file", Request([new SourceColumnRef("Data")]), path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None, [new SchemaColumn("Data", 0, typeof(JsonElement))],
                new Dictionary<string, string> { [JsonParallelScanOptions.MaximumParallelismSettingName] = parallelism },
                executionPlan: plan);
            values = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk)
                .Select(row => row.GetValue<JsonElement>(0)).ToArray();
        });

        CollectionAssert.AreEqual(expected, values.Select(value => value.GetRawText()).ToArray());
        Assert.AreNotEqual(values[0], values[1]);
        Assert.AreEqual("a", values[0][0].GetProperty("escape").GetString());
    }

    [TestMethod]
    public void SingleProjectionReadsOnlyTheExactNameAcrossMixedJsonKinds()
    {
        string[] records =
        [
            """{"Kind":true,"KindX":false}""",
            """{"Other":{},"K\u0069nd":"a\u0062"}""",
            """{"KindX":3,"Kind":-2.0e2}""",
            """{"Kind":[1, 2],"Extra":{"Kind":false}}""",
            """{"Other":0}"""
        ];
        string[] expected = ["true", @"""a\u0062""", "-2.0e2", "[1, 2]", null];
        var json = "[" + string.Join(",", Enumerable.Range(0, 257).Select(i => records[i % records.Length])) + "]";
        WithJson(json, path =>
        {
            using var query = Compile($"select JsonText(Kind) from json.file('{QueryPath(path)}')");
            var actual = query.Run().Select(row => row.GetValue<string>(0)).ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, 257).Select(i => expected[i % expected.Length]).ToArray(),
                actual);
        });
    }

    [TestMethod]
    public void StructuredProjectionChecksCancellationBeforeEmittingPendingRows()
    {
        var json = "[" + string.Join(",", Enumerable.Repeat("{\"Data\":[1]}", 100)) + "]";
        WithJson(json, path =>
        {
            using var cancellation = new CancellationTokenSource();
            var plan = new JsonSchema().TryPlanSource("file", Request([new SourceColumnRef("Data")]), path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                cancellation.Token, [new SchemaColumn("Data", 0, typeof(JsonElement))], executionPlan: plan);
            var writer = new Mock<IChunkWriter<JsonElement>>(MockBehavior.Strict);
            using var processor = new JsonQueryRowProcessor<JsonElement, ElementMaterializer>(
                JsonSchemaDiscovery.GetSnapshot(path), context,
                new QueryRowShape([new QueryRowField(0, 0, "Data", typeof(JsonElement), false)]),
                writer.Object, null, cancellation.Token);

            Assert.IsTrue(processor.Process("{\"Data\":[1]}"u8));
            cancellation.Cancel();
            Assert.ThrowsExactly<OperationCanceledException>(processor.Complete);
            writer.VerifyNoOtherCalls();
        });
    }

    private readonly struct ElementMaterializer : IQueryRowMaterializer<JsonElement>
    {
        public static JsonElement Materialize<TReader>(scoped ref TReader reader)
            where TReader : IQuerySourceFieldReader, allows ref struct => reader.Read<JsonElement>(0);
    }

    [TestMethod]
    public void ProjectedArraysPreserveNullsAndOrderAfterFilteringAndSlicing()
    {
        var json = "[" + string.Join(",", Enumerable.Range(0, 600).Select(i => (i % 5) switch
        {
            0 => $"{{\"Id\":{i}}}",
            1 => $"{{\"Id\":{i},\"Payload\":null}}",
            2 => $"{{\"Id\":{i},\"Payload\":[]}}",
            _ => $"{{\"Id\":{i},\"Pay\\u006coad\":[{i},[\"x\",null]]}}"
        })) + "]";
        WithJson(json, path =>
        {
            using var query = Compile($"select Length(Payload), JsonText(Payload) from json.file('{QueryPath(path)}') " +
                "where Id > 9 skip 9 take 277");
            var rows = query.Run().ToArray();
            Assert.AreEqual(277, rows.Length);
            for (var n = 0; n < rows.Length; n++)
            {
                var id = n + 19;
                int? expected = id % 5 < 2 ? null : id % 5 == 2 ? 0 : 2;
                var text = expected == null ? null : expected == 0 ? "[]" : $"[{id},[\"x\",null]]";
                Assert.AreEqual(expected, rows[n].GetValue<int?>(0));
                Assert.AreEqual(text, rows[n].GetValue<string>(1));
            }
        });
    }

    [TestMethod]
    public void StructuredProjectionDoesNotConvertAnObjectToAnArray()
    {
        var json = "[" + string.Join(",", Enumerable.Repeat("{\"Data\":[1]}", 150)) + ",{\"Data\":{}}]";
        WithJson(json, path =>
        {
            using var query = Compile($"select Sum(Length(Data)) from json.file('{QueryPath(path)}')");
            var error = Assert.ThrowsExactly<Musoq.Runtime.Exceptions.QueryExecutionException>(
                () => query.Run().ToArray());
            Assert.IsInstanceOfType<InvalidOperationException>(error.GetBaseException());
        });
    }

    [TestMethod]
    public void FilteredProjectionResetsMissingFieldsAndChecksAllTermsBeforeSlicing()
    {
        WithJson("[{\"Name\":\"skip\",\"Id\":2},{\"Name\":\"reject\",\"Id\":8}," +
                 "{\"\\u0049d\":3},{\"Name\":\"A\\u0064a\",\"Id\":4},{\"Id\":5}]", path =>
        {
            using var tableQuery = Compile($"select Name from json.file('{QueryPath(path)}') " +
                "where Id >= 2 and Id < 6 skip 1 take 2");
            var table = tableQuery.Run().ToList();
            Assert.AreEqual(2, table.Count);
            Assert.IsNull(table[0].ReadValue(0));
            Assert.AreEqual("Ada", table[1].ReadValue(0));
        });
    }

    [TestMethod]
    public void NarrowProjectionHandlesEscapedNamesAndMissingValuesInReorderedObjects()
    {
        WithJson("[{\"Other\":9,\"Name\":\"first\",\"\\u0049d\":1}," +
                 "{\"Id\":2,\"OtherName\":\"ignored\"},{\"Name\":\"third\",\"Id\":3}]", path =>
        {
            using var tableQuery = Compile($"select Id, Name from json.file('{QueryPath(path)}')");
            var table = tableQuery.Run().ToList();
            Assert.AreEqual(3, table.Count);
            Assert.AreEqual(1L, table[0].ReadValue(0));
            Assert.AreEqual("first", table[0].ReadValue(1));
            Assert.IsNull(table[1].ReadValue(1));
            Assert.AreEqual("third", table[2].ReadValue(1));
        });
    }

    [TestMethod]
    public void Query_WhenTypedNullableValuesFeedBoundedWindows_ShouldRetainExactTypesAndEmptyFrameResults()
    {
        WithJson("[{\"Id\":1,\"Amount\":1.25},{\"Id\":2,\"Amount\":null},{\"Id\":3,\"Amount\":2.5}]", path =>
        {
            var query = $"select Id, Sum(Amount) over (order by Id rows between 1 preceding and current row) as Total, " +
                        $"Count(Amount) over (order by Id rows between 1 following and 1 following) as Following " +
                        $"from json.file('{QueryPath(path)}') order by Id";
            using var compiled = Compile(query);
            var table = compiled.Run();
            var rows = table.ToArray();
            var columns = table.Columns.ToArray();
            CollectionAssert.AreEqual(new[] { "Id", "Total", "Following" }, columns.Select(column => column.ColumnName).ToArray());
            CollectionAssert.AreEqual(new[] { typeof(long), typeof(decimal?), typeof(long) }, columns.Select(column => column.ColumnType).ToArray());
            Assert.AreEqual(3, rows.Length);
            CollectionAssert.AreEqual(new long[] { 1, 2, 3 }, rows.Select(row => row.GetValue<long>(0)).ToArray());
            CollectionAssert.AreEqual(new decimal?[] { 1.25m, 1.25m, 2.5m }, rows.Select(row => row.GetValue<decimal?>(1)).ToArray());
            CollectionAssert.AreEqual(new long[] { 0, 1, 0 }, rows.Select(row => row.GetValue<long>(2)).ToArray());
        });
    }

    [TestMethod]
    public void Query_WhenConcreteNumericRowsFeedGroupedFunctions_UsesTypedSourceTransfer()
    {
        WithJson("[{\"Team\":\"A\",\"Amount\":1.25},{\"Team\":\"A\",\"Amount\":2.5},{\"Team\":\"B\",\"Amount\":null}]", path =>
        {
            var query = $"select Team, Sum(Amount) as Total, Count(Amount) as Present " +
                        $"from json.file('{QueryPath(path)}') group by Team order by Team";
            using var compiled = Compile(query);
            var tableStream = compiled.Run();
            var table = tableStream.ToList();
            Assert.AreEqual(2, table.Count);
            CollectionAssert.AreEqual(new[] { "Team", "Total", "Present" },
                tableStream.Columns.Select(column => column.ColumnName).ToArray());
            var columns = tableStream.Columns.ToArray();
            Assert.AreEqual(typeof(decimal?), columns[1].ColumnType);
            Assert.AreEqual(typeof(long), columns[2].ColumnType);
            Assert.AreEqual("A", table[0].GetValue<string>(0));
            Assert.AreEqual(3.75m, table[0].GetValue<decimal?>(1));
            Assert.AreEqual(2L, table[0].GetValue<long>(2));
            Assert.AreEqual("B", table[1].GetValue<string>(0));
            Assert.IsNull(table[1].GetValue<decimal?>(1));
            Assert.AreEqual(0L, table[1].GetValue<long>(2));

            var inspected = InstanceCreator.CompileForInspection(query, $"JsonTyped_{Guid.NewGuid():N}",
                new JsonSchemaProvider(), new TypedNullLoggerResolver(),
                new CompilationOptions(ParallelizationMode.Full, usePrimitiveTypeValidation: true));
            StringAssert.Contains(inspected.GeneratedCSharpCode, "QuerySourceInvocation<");
            StringAssert.Contains(inspected.GeneratedCSharpCode, "Read<decimal?>");
            Assert.IsFalse(inspected.GeneratedCSharpCode.Contains("GetRowSource<object", StringComparison.Ordinal));
        });
    }

    private sealed class TypedNullLoggerResolver : ILoggerResolver
    {
        public ILogger ResolveLogger() => NullLogger.Instance;
        public ILogger<T> ResolveLogger<T>() => NullLogger<T>.Instance;
    }

    [TestMethod]
    public void Query_WhenNumericPredicateIsAccepted_FiltersInsideSource()
    {
        WithJson("[{\"Id\":1},{\"Id\":2},{\"Id\":3},{\"Id\":4}]", path =>
        {
            using var tableQuery = Compile($"select Id from json.file('{QueryPath(path)}') where Id >= 3");
            var table = tableQuery.Run();

            CollectionAssert.AreEqual(new object[] { 3L, 4L }, table.Select(row => row.ReadValue(0)).ToArray());
        });
    }

    [TestMethod]
    public void Query_WhenEscapedStringPredicateIsAccepted_UsesDecodedOrdinalValue()
    {
        WithJson("[{\"Name\":\"A\\u0064a\"},{\"Name\":\"Grace\"}]", path =>
        {
            using var tableQuery = Compile($"select Name from json.file('{QueryPath(path)}') where Name = 'Ada'");
            var table = tableQuery.Run().ToList();

            Assert.AreEqual(1, table.Count);
            Assert.AreEqual("Ada", table[0].ReadValue(0));
        });
    }

    [TestMethod]
    public void Query_WhenPropertyNameIsEscaped_BindsWithoutChangingItsName()
    {
        WithJson("[{\"\\u004eame\":\"Ada } \\\"Lovelace\\\"\"}]", path =>
        {
            using var tableQuery = Compile($"select Name from json.file('{QueryPath(path)}')");
            var table = tableQuery.Run().ToList();

            Assert.AreEqual("Ada } \"Lovelace\"", table[0].ReadValue(0));
        });
    }

    [TestMethod]
    public void Query_WhenUnselectedValueCrossesInputBuffers_SkipsItWithoutChangingProjection()
    {
        var payload = new string('x', 2 * 1024 * 1024) + " } ] \\\" still text";
        WithJson($"[{{\"Payload\":\"{payload.Replace("\\", "\\\\").Replace("\"", "\\\"")}\",\"Id\":7}}]", path =>
        {
            using var tableQuery = Compile($"select Id from json.file('{QueryPath(path)}')");
            var table = tableQuery.Run().ToList();

            Assert.AreEqual(1, table.Count);
            Assert.AreEqual(7L, table[0].ReadValue(0));
        });
    }

    [TestMethod]
    public void Query_WhenRowsAreRandomAndSparse_MatchesSystemTextJsonReference()
    {
        WithGeneratedJson(1_000, path =>
        {
            using var tableQuery = Compile(
                    $"select Id, Text, Score from json.file('{QueryPath(path)}') where Id >= 500");
            var table = tableQuery.Run().ToList();
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var expected = document.RootElement.EnumerateArray()
                .Where(row => row.GetProperty("Id").GetInt64() >= 500)
                .Select(row => new object[]
                {
                    row.GetProperty("Id").GetInt64(),
                    row.TryGetProperty("Text", out var text) ? text.GetString() : null,
                    row.TryGetProperty("Score", out var score) ? score.GetDecimal() : null
                })
                .ToArray();

            Assert.AreEqual(expected.Length, table.Count);
            for (var index = 0; index < expected.Length; index++)
                CollectionAssert.AreEqual(expected[index], table[index].ReadValues().ToArray());
        });
    }

    [TestMethod]
    public void JsonSource_WhenTakeIsAccepted_StopsFramingAtRequestedRow()
    {
        WithJson("[{\"Id\":1},{\"Id\":2},{\"Id\":3},{\"Id\":4}]", path =>
        {
            var schema = new JsonSchema();
            var request = Request([new SourceColumnRef("Id")], take: 2);
            var plan = schema.TryPlanSource("file", request, path).ExecutionPlan;
            var capture = new DataSourceProgressCapture();
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Id", 0, typeof(long))],
                executionPlan: plan,
                dataSourceProgressCallback: capture.Handler);

            var rows = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk).ToArray();

            Assert.AreEqual(2, rows.Length);
            Assert.AreEqual(2L, capture.For("json", DataSourcePhase.RowsRead).Single().RowsProcessed);
            Assert.AreEqual(4L, capture.For("json", DataSourcePhase.RowsKnown).Single().TotalRows);
        });
    }

    [TestMethod]
    public void JsonSource_WhenProjectionHasNoColumns_EmitsOneEmptyRowPerRecord()
    {
        WithJson("[{\"Id\":1},{\"Id\":2},{\"Id\":3}]", path =>
        {
            var plan = new SourceExecutionPlan
            {
                Identity = new SourceIdentity("json", "file", "zero", "source"),
                AcceptedColumns = [],
                AcceptedOrderBy = [],
                Properties = new Dictionary<string, object>
                {
                    [JsonPlanning.ReadPlanPropertyName] = new JsonReadPlan(true)
                }
            };
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                executionPlan: plan);

            var chunks = new NativeJsonFixtureSource(path, context).Chunks.ToArray();
            var rows = chunks.SelectMany(chunk => chunk).ToArray();

            Assert.IsTrue(chunks.Length > 0);
            Assert.IsTrue(chunks.All(chunk =>
                chunk is NativeQueryRowFixtures.FixtureChunk observed &&
                observed.StorageType.GetGenericTypeDefinition() == typeof(RepeatedValueChunk<>)));
            Assert.AreEqual(3, rows.Length);
            Assert.IsTrue(rows.All(row => row.Length == 0));
            Assert.IsTrue(rows.All(row => ReferenceEquals(row, rows[0])));
        });
    }

    [TestMethod]
    public void JsonSource_WhenUnescapedStringRepeats_ReusesSnapshotStringInstance()
    {
        WithJson("[{\"Name\":\"Station-A\"},{\"Name\":\"Station-A\"}]", path =>
        {
            var plan = new JsonSchema()
                .TryPlanSource("file", Request([new SourceColumnRef("Name")]), path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Name", 0, typeof(string))],
                executionPlan: plan);
            var rows = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk).ToArray();

            Assert.AreEqual(2, rows.Length);
            Assert.AreSame(rows[0][0], rows[1][0]);
        });
    }

    [TestMethod]
    public void JsonSource_WhenZeroColumnProjectionHasPredicate_StillParsesAndFiltersRows()
    {
        WithJson("[{\"Id\":1},{\"Id\":2},{\"Id\":3}]", path =>
        {
            var plan = new JsonSchema()
                .TryPlanSource(
                    "file",
                    Request([], predicate: GreaterThan("Id", 1L)),
                    path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [],
                executionPlan: plan);
            var rows = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk).ToArray();

            Assert.AreEqual(2, rows.Length);
            Assert.IsTrue(rows.All(row => ReferenceEquals(row, rows[0])));
        });
    }

    [TestMethod]
    public void JsonSource_WhenExplicitConversionFails_ThrowsInsteadOfReturningNull()
    {
        WithJson("{\"Value\":\"not-a-number\"}", path =>
        {
            var plan = new SourceExecutionPlan
            {
                Identity = new SourceIdentity("json", "file", "conversion", "source"),
                AcceptedColumns = [new SourceColumnRef("Value")],
                AcceptedOrderBy = []
            };
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(decimal))],
                executionPlan: plan);
            var source = new NativeJsonFixtureSource(path, context);

            var exception = Assert.ThrowsExactly<FormatException>(() =>
                source.Chunks.SelectMany(chunk => chunk).ToArray());

            StringAssert.Contains(exception.Message, "Value");
        });
    }

    [TestMethod]
    public void Query_WhenNestedValueIsSelected_MaterializesOnlyThatContainer()
    {
        WithJson("{\"Id\":1,\"Payload\":{\"Name\":\"Ada\",\"Values\":[1,2,3]}}", path =>
        {
            var plan = new JsonSchema()
                .TryPlanSource("file", Request([new SourceColumnRef("Payload")]), path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Payload", 0, typeof(object))],
                executionPlan: plan);
            var rows = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk).ToArray();
            var payload = rows[0].GetValue<JsonElement>(0);

            Assert.AreEqual("Ada", payload.GetProperty("Name").GetString());
            CollectionAssert.AreEqual(new long[] { 1L, 2L, 3L },
                payload.GetProperty("Values").EnumerateArray().Select(static value => value.GetInt64()).ToArray());
        });
    }

    [TestMethod]
    public void Query_WhenColumnKindsConflict_MaterializesEachScalarAsConcreteJsonElement()
    {
        WithJson("[{\"Value\":1},{\"Value\":\"one\"},{\"Value\":true}]", path =>
        {
            var plan = new JsonSchema()
                .TryPlanSource("file", Request([new SourceColumnRef("Value")]), path)
                .ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                CancellationToken.None,
                [new SchemaColumn("Value", 0, typeof(object))],
                executionPlan: plan);
            var rows = new NativeJsonFixtureSource(path, context).Chunks.SelectMany(chunk => chunk).ToArray();

            Assert.AreEqual(3, rows.Length);
            Assert.AreEqual(1L, rows[0].GetValue<JsonElement>(0).GetInt64());
            Assert.AreEqual("one", rows[1].GetValue<JsonElement>(0).GetString());
            Assert.IsTrue(rows[2].GetValue<JsonElement>(0).GetBoolean());
        });
    }

    [TestMethod]
    public void Query_WhenNumericKindsAreInferred_MaterializesContractTypes()
    {
        WithJson("{\"Integer\":1,\"Fraction\":1.25,\"Exponent\":1e2}", path =>
        {
            using var tableQuery = Compile(
                    $"select Integer, Fraction, Exponent from json.file('{QueryPath(path)}')");
            var table = tableQuery.Run().ToList();

            Assert.IsInstanceOfType<long>(table[0].ReadValue(0));
            Assert.IsInstanceOfType<decimal>(table[0].ReadValue(1));
            Assert.IsInstanceOfType<double>(table[0].ReadValue(2));
        });
    }

    private static SourcePlanRequest Request(
        IReadOnlyList<SourceColumnRef> columns,
        long? take = null,
        SourcePredicateExpression predicate = null)
    {
        return new SourcePlanRequest
        {
            Identity = new SourceIdentity("json", "file", Guid.NewGuid().ToString("N"), "source"),
            RequiredColumns = columns,
            SourceRuntimeSettings = new Dictionary<string, string>(),
            Predicate = predicate,
            OrderBy = [],
            Skip = null,
            Take = take
        };
    }

    private static SourcePredicateComparison GreaterThan(string columnName, object value)
    {
        return new SourcePredicateComparison(
            SourcePredicateComparisonOperator.GreaterThan,
            new SourcePredicateColumn(new SourceColumnRef(columnName)),
            new SourcePredicateLiteral(value));
    }

    private static CompiledQuery Compile(string query)
    {
        return InstanceCreatorHelpers.CompileForExecution(
            query,
            $"JsonStreaming_{Guid.NewGuid():N}",
            new JsonSchemaProvider(),
            EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables());
    }

    private static string QueryPath(string path)
    {
        return Path.GetFullPath(path).Replace('\\', '/').Replace("'", "''", StringComparison.Ordinal);
    }

    private static void WithGeneratedJson(int rowCount, Action<string> assertion)
    {
        var path = TempPath();
        try
        {
            using (var stream = File.Create(path))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartArray();
                for (var row = 0; row < rowCount; row++)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("Id", row);
                    if (row % 3 != 0)
                        writer.WriteString("Text", row % 7 == 0 ? $"row-}}-\\\"-{row}" : $"row-{row}");
                    if (row % 5 != 0)
                        writer.WriteNumber("Score", row / 10m);
                    if ((row & 1) == 0)
                        writer.WriteBoolean("Active", true);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
            }

            assertion(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WithJson(string json, Action<string> assertion)
    {
        var path = TempPath();
        File.WriteAllText(path, json, new UTF8Encoding(false));
        try
        {
            assertion(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string TempPath()
    {
        return Path.Combine(Path.GetTempPath(), $"musoq-json-stream-{Guid.NewGuid():N}.json");
    }
}
