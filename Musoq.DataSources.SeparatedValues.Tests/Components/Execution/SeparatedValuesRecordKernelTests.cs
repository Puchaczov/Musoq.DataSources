#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Structured;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Execution;

[TestClass]
public class SeparatedValuesRecordKernelTests
{
    [TestMethod]
    public void UnquotedProjectionMatchesRecordTraversalAcrossChangingWidths()
    {
        int[] ordinals = [0, 2, 2, 5];
        var pool = new StructuredStringPool(6);
        var projected = new SeparatedValuesPhysicalFieldTraversal(ordinals, pool, CultureInfo.InvariantCulture);
        var enumerated = new SeparatedValuesPhysicalFieldTraversal(ordinals, pool, CultureInfo.InvariantCulture);
        const byte separator = (byte)'|';

        foreach (var text in new[] { "é|b|猫|d|e|f", "a||", "||c", "a", "", "a|b|c|||f||", "||" })
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var record = new SeparatedValuesUtf8Record(bytes, separator, 0, bytes.Length);
            enumerated.BeginRecord();
            var width = 0;
            var binding = 0;
            foreach (var field in record)
                enumerated.CaptureField(width++, field, default, ref binding);

            Assert.AreEqual(width, projected.CaptureUnquotedProjection(bytes, separator), text);
            for (var index = 0; index < ordinals.Length; index++)
            {
                ref readonly var expected = ref enumerated.GetLocation(index);
                ref readonly var actual = ref projected.GetLocation(index);
                Assert.AreEqual(expected.Present, actual.Present, text);
                Assert.AreEqual(expected.IsNull, actual.IsNull, text);
                Assert.AreEqual(expected.Offset, actual.Offset, text);
                Assert.AreEqual(expected.Length, actual.Length, text);
            }
        }
    }

    [TestMethod]
    public void DenseProjectionRequiresEveryOrdinalOnceInPhysicalOrder()
    {
        var pool = new StructuredStringPool(3);
        foreach (var ordinals in new int[][] { [], [0, 1], [0, 0, 2], [1, 0, 2] })
        {
            var fields = new SeparatedValuesPhysicalFieldTraversal(ordinals, pool, CultureInfo.InvariantCulture);
            Assert.IsFalse(fields.CoversEveryField(3));
        }
    }

    [TestMethod]
    public void ValidatedProjectionClearsMissingFieldsAndRestoresEmptyAndUtf8Values()
    {
        var pool = new StructuredStringPool(4);
        foreach (var width in new[] { 1, 2, 4 })
        {
            var ordinals = System.Linq.Enumerable.Range(0, width);
            var expected = new SeparatedValuesPhysicalFieldTraversal([.. ordinals], pool, CultureInfo.InvariantCulture);
            var actual = new SeparatedValuesPhysicalFieldTraversal([.. ordinals], pool, CultureInfo.InvariantCulture);
            Assert.IsTrue(actual.CoversEveryField(width));
            foreach (var text in new[] { "one|Łódź|three|4", "missing", "|", "a|||", "a|b|c|d" })
            {
                var values = text.Split('|');
                var bytes = Encoding.UTF8.GetBytes(string.Join("|", values, 0, Math.Min(width, values.Length)));
                Assert.AreEqual(expected.CaptureUnquotedProjection(bytes, (byte)'|'),
                    actual.CaptureValidatedProjection(bytes, (byte)'|'));
                for (var index = 0; index < width; index++)
                    Assert.AreEqual(expected.GetLocation(index), actual.GetLocation(index));
            }
        }
    }

    [TestMethod]
    public void DenseRecordsAfterQuotedAndRaggedRowsDoNotReuseStaleMetadata()
    {
        var fields = new SeparatedValuesPhysicalFieldTraversal([0, 1], new StructuredStringPool(2),
            CultureInfo.InvariantCulture);
        fields.CaptureValidatedProjection("first,1"u8, (byte)',');

        var quoted = "\"a\"\"b\",2"u8;
        var record = new SeparatedValuesUtf8Record(quoted, (byte)',', 0, quoted.Length);
        fields.BeginRecord();
        var binding = 0;
        var index = 0;
        foreach (var field in record)
            fields.CaptureField(index++, field, default, ref binding);
        Assert.IsTrue(fields.GetLocation(0).NeedsUnescaping);

        fields.CaptureValidatedProjection("plain,3"u8, (byte)',');
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(0, 5), fields.GetLocation(0));
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(6, 1), fields.GetLocation(1));

        fields.CaptureUnquotedProjection("short"u8, (byte)',');
        Assert.IsFalse(fields.GetLocation(1).Present);
        fields.CaptureValidatedProjection("ok,42"u8, (byte)',');
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(3, 2), fields.GetLocation(1));
    }

    [TestMethod]
    public void SparseRepeatedProjectionsResetQuotedAndMissingLocations()
    {
        var fields = new SeparatedValuesPhysicalFieldTraversal([0, 2, 2], new StructuredStringPool(3),
            CultureInfo.InvariantCulture);
        fields.CaptureUnquotedProjection("one,x,last"u8, (byte)',');
        var quoted = "\"a\"\"b\",x,\"\""u8;
        var record = new SeparatedValuesUtf8Record(quoted, (byte)',', 0, quoted.Length);
        fields.BeginRecord();
        var binding = 0;
        var index = 0;
        foreach (var field in record)
            fields.CaptureField(index++, field, default, ref binding);
        Assert.IsTrue(fields.GetLocation(0).NeedsUnescaping);
        Assert.IsTrue(fields.GetLocation(2).WasQuoted);

        Assert.AreEqual(2, fields.CaptureUnquotedProjection("short,x"u8, (byte)','));
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(0, 5), fields.GetLocation(0));
        Assert.IsFalse(fields.GetLocation(1).Present);
        Assert.IsFalse(fields.GetLocation(2).Present);

        Assert.AreEqual(3, fields.CaptureUnquotedProjection("a,x,"u8, (byte)','));
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(4, 0), fields.GetLocation(1));
        Assert.AreEqual(fields.GetLocation(1), fields.GetLocation(2));
        Assert.AreEqual(4, fields.CaptureUnquotedProjection("b,y,ok,"u8, (byte)','));
        Assert.AreEqual(SeparatedValuesFieldLocation.Unquoted(4, 2), fields.GetLocation(2));
    }

    [TestMethod]
    public void UnprojectedTailStillCountsEmptyFields()
    {
        var pool = new StructuredStringPool(5);
        var none = new SeparatedValuesPhysicalFieldTraversal([], pool, CultureInfo.InvariantCulture);
        var prefix = new SeparatedValuesPhysicalFieldTraversal([0], pool, CultureInfo.InvariantCulture);

        Assert.AreEqual(5, none.CaptureUnquotedProjection("a,b,c,,"u8, (byte)','));
        Assert.AreEqual(5, prefix.CaptureUnquotedProjection("a,b,c,,"u8, (byte)','));
        Assert.AreEqual(1, none.CaptureUnquotedProjection(""u8, (byte)','));
    }

    [TestMethod]
    public void StructuralFieldsPreserveProjectedOrdinalsAndDetectExcessEmptyFields()
    {
        WithCsv("A,B,C,D,E\n1,unused,3,alpha,beta\n", path =>
        {
            var (contract, context) = CreateKernelContext(path, 1L);
            var (kernel, projector) = CreateQueryKernel(contract, context);
            var bytes = "1,unused,3,,"u8;
            var record = new SeparatedValuesUtf8Record(bytes, (byte)',', 0, bytes.Length);
            Assert.IsTrue(kernel.PrepareUnquoted(record, (byte)',', 1));
            Assert.AreEqual(5L, kernel.FieldsVisited);
            Assert.AreEqual(3L, projector.Materialize(record, 1).Item0);
            Assert.ThrowsExactly<StructuredSchemaDriftException>(() =>
            {
                var extra = "1,unused,3,,,"u8;
                kernel.PrepareUnquoted(new SeparatedValuesUtf8Record(extra, (byte)',', 0, extra.Length), (byte)',', 2);
            });
        });
    }

    [TestMethod]
    public void AcceptedRecord_IsWalkedOnceAndMaterializedOnlyOnDemand()
    {
        WithCsv("A,B,C\n1,2,3\n", path =>
        {
            var (contract, context) = CreateKernelContext(path, 1L);
            var (kernel, projector) = CreateQueryKernel(contract, context);
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',');
            Assert.IsTrue(reader.TryRead(out _));
            Assert.IsTrue(reader.TryRead(out var record));

            Assert.IsTrue(kernel.Prepare(record, 1));
            Assert.AreEqual(3L, kernel.FieldsVisited);
            Assert.AreEqual(3L, kernel.ParsedFields);
            Assert.AreEqual(0L, kernel.MaterializedRowCount);

            var row = projector.Materialize(record, 1);

            Assert.AreEqual(3L, kernel.FieldsVisited);
            Assert.AreEqual(3L, kernel.ParsedFields, "Materialization must reuse sampled numeric scratch values.");
            Assert.AreEqual(1L, kernel.MaterializedRowCount);
            Assert.AreEqual(3L, row.Item0);
        });
    }

    [TestMethod]
    public void SampledFieldUsedByValidationPredicateAndProjection_IsParsedOnce()
    {
        WithCsv("A,B,C\n1,2,3\n", path =>
        {
            var predicate = new SourcePredicateComparison(
                SourcePredicateComparisonOperator.Equal,
                new SourcePredicateColumn(new SourceColumnRef("C")),
                new SourcePredicateLiteral(3L));
            var settings = new Dictionary<string, string>
            {
                [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000"
            };
            var request = new SourcePlanRequest
            {
                Identity = SourceIdentity.Empty,
                RequiredColumns = [new SourceColumnRef("C")],
                SourceRuntimeSettings = settings,
                Predicate = predicate,
                OrderBy = [],
                Skip = null,
                Take = null
            };
            var plan = new SeparatedValuesSchema().TryPlanSource("comma", request, path, true, 0).ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                allColumns: [new SchemaColumn("C", 0, typeof(long?))],
                executionPlan: plan);
            var (kernel, projector) = CreateQueryKernel(SeparatedValuesSourceContract.From(plan), context);
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',');
            Assert.IsTrue(reader.TryRead(out _));
            Assert.IsTrue(reader.TryRead(out var record));

            Assert.IsTrue(kernel.Prepare(record, 1));
            Assert.AreEqual(3L, kernel.ParsedFields);
            Assert.AreEqual(3L, projector.Materialize(record, 1).Item0);
            Assert.AreEqual(3L, kernel.ParsedFields);
        });
    }

    [TestMethod]
    public void RejectedRecord_DoesNotAllocateAnEvaluatorRow()
    {
        WithCsv("A,B,C\n1,2,3\n", path =>
        {
            var (contract, context) = CreateKernelContext(path, 9L);
            var (kernel, _) = CreateQueryKernel(contract, context);
            using var reader = new SeparatedValuesUtf8Reader(path, (byte)',');
            Assert.IsTrue(reader.TryRead(out _));
            Assert.IsTrue(reader.TryRead(out var record));

            Assert.IsFalse(kernel.Prepare(record, 1));

            Assert.AreEqual(3L, kernel.FieldsVisited);
            Assert.AreEqual(0L, kernel.MaterializedRowCount);
        });
    }

    private static (SeparatedValuesSourceContract Contract, SourceExecutionContext Context) CreateKernelContext(
        string path,
        long expected)
    {
        var predicate = new SourcePredicateComparison(
            SourcePredicateComparisonOperator.Equal,
            new SourcePredicateColumn(new SourceColumnRef("A")),
            new SourcePredicateLiteral(expected));
        var settings = new Dictionary<string, string>
        {
            [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000"
        };
        var request = new SourcePlanRequest
        {
            Identity = SourceIdentity.Empty,
            RequiredColumns = [new SourceColumnRef("C")],
            SourceRuntimeSettings = settings,
            Predicate = predicate,
            OrderBy = [],
            Skip = null,
            Take = null
        };
        var plan = new SeparatedValuesSchema()
            .TryPlanSource("comma", request, path, true, 0)
            .ExecutionPlan;
        var context = RuntimeV2TestContexts.CreateExecutionContext(
            allColumns: [new SchemaColumn("C", 0, typeof(long?))],
            executionPlan: plan);
        return (SeparatedValuesSourceContract.From(plan), context);
    }

    private static (
        SeparatedValuesRecordKernel Kernel,
        SeparatedValuesQueryRowProjector<
            TestRow1<long?>,
            SeparatedValuesNativeTestSource.TestRow1Materializer<long?>> Projector) CreateQueryKernel(
        SeparatedValuesSourceContract contract,
        SourceExecutionContext context)
    {
        var layout = (StructuredExecutionLayout)context.Plan.Properties![
            SeparatedValuesPlanning.LayoutPropertyName]!;
        var shape = SeparatedValuesNativeTestSource.CreateShape(context, typeof(long?));
        Assert.IsTrue(SeparatedValuesQueryShapeMapping.TryCreate(
            contract,
            layout,
            context.AllColumns,
            shape,
            out var mapping,
            out var reason), reason);
        var kernel = SeparatedValuesRecordProgram
            .CompileQuery(contract, context, mapping!)
            .CreateExecutor();
        return (
            kernel,
            kernel.CreateQueryProjector<
                TestRow1<long?>,
                SeparatedValuesNativeTestSource.TestRow1Materializer<long?>>());
    }

    private static void WithCsv(string contents, Action<string> assertion)
    {
        var path = Path.Combine(Path.GetTempPath(), $"musoq-csv-kernel-{Guid.NewGuid():N}.csv");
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
