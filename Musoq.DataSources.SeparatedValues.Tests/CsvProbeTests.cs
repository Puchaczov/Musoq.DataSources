using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Sources;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;
using Musoq.DataSources.Structured;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Tests;

[TestClass]
public class CsvProbeTests
{
    [TestMethod]
    public void ProbeAfterObtainingChunks_RejectsMissesAndPreservesInvalidKeys()
    {
        var path = Path.GetTempFileName();
        try
        {
            foreach (var parallel in new[] { false, true })
            foreach (var invalid in new[] { false, true })
            {
                File.WriteAllText(path, "Id,Body\n1,no\n2,\"a\"\"b\"\n2,c\n3,no\n,n\n" + (invalid ? "bad,key\n" : ""));
                var dialect = SeparatedValuesDialect.Strict((byte)',');
                var identity = StructuredFileIdentity.Capture(path, SeparatedValuesFormat.CreateParserOptions(dialect, true, 0));
                var snapshot = new StructuredSchemaSnapshot(identity,
                [
                    new("Id", 0, new(StructuredValueKind.Long, true), 0, typeof(int?), typeof(int?)),
                    new("Body", 1, new(StructuredValueKind.String, true), 0, typeof(string), typeof(string))
                ], 0);
                var contract = new SeparatedValuesSourceContract(snapshot, SeparatedValuesSchemaResolutionMode.Declared,
                    false, 0, 0, TimeSpan.Zero, dataStartOffset: 8, dialect: dialect);
                var request = SourcePlanRequest.Empty(SourceIdentity.Empty) with { RequiredColumns = [new("Id"), new("Body")] };
                var plan = SeparatedValuesSourcePlanner.Plan(contract, request);
                Assert.AreEqual("Id", plan.Int32ProbeFilterColumn);
                Assert.IsNull(SeparatedValuesSourcePlanner.Plan(contract, request with { Take = 1 }).Int32ProbeFilterColumn);
                var context = RuntimeV2TestContexts.CreateExecutionContext(
                    allColumns: [new SchemaColumn("Id", 0, typeof(int?)), new SchemaColumn("Body", 1, typeof(string))],
                    executionPlan: plan.ExecutionPlan, sourceRuntimeSettings: new Dictionary<string, string>
                        { ["separatedvalues.max_parallelism"] = parallel ? "4" : "1" });
                var shape = SeparatedValuesNativeTestSource.CreateShape(context, typeof(int?), typeof(string));
                var pipeline = new SeparatedValuesScanPipeline(
                    new SeparatedValuesParallelBlockScanPipeline(blockSize: 16), forceParallel: parallel);
                var source = new SeparatedValuesQueryRowSource<TestRow2<int?, string>,
                    SeparatedValuesNativeTestSource.TestRow2Materializer<int?, string>>(
                    path, ",", true, 0, new(context, shape), pipeline);
                var wrapped = new SeparatedValuesProbeSource<TestRow2<int?, string>,
                    SeparatedValuesNativeTestSource.TestRow2Materializer<int?, string>>(source, "Id", default);
                var chunks = wrapped.Chunks;
                using var offer = Int32ProbeFilter.Offer(wrapped, "Id", new Dictionary<int, int> { [2] = 1 }, default);
                Assert.IsTrue(wrapped.HasOffer);
                if (invalid)
                {
                    var failure = Assert.Throws<Exception>(() => chunks.ToArray());
                    StringAssert.Contains(failure.ToString(), "Id");
                }
                else CollectionAssert.AreEqual(new[] { "a\"b", "c" },
                    chunks.SelectMany(c => c).Select(r => r.Item1).ToArray());
                Assert.IsNull(source.Probe);
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RejectedRows_StillValidateNumericFieldsOnEitherSide()
    {
        var path = Path.GetTempFileName();
        try
        {
            foreach (var first in new[] { false, true })
            foreach (var parallel in new[] { false, true })
            {
                File.WriteAllText(path, first ? "Id,Service\n1,keep\nbad,no\n" : "Service,Id\nkeep,1\nno,bad\n");
                var settings = new Dictionary<string, string>
                {
                    [SeparatedValuesInferenceOptions.MaximumRowsSettingName] = "1",
                    [SeparatedValuesInferenceOptions.MaximumTimeMillisecondsSettingName] = "1000",
                    ["separatedvalues.max_parallelism"] = parallel ? "4" : "1"
                };
                var request = SourcePlanRequest.Empty(SourceIdentity.Empty) with
                {
                    SourceRuntimeSettings = settings, RequiredColumns = [new("Service")],
                    Predicate = new SourcePredicateComparison(SourcePredicateComparisonOperator.Equal,
                        new SourcePredicateColumn(new("Service")), new SourcePredicateLiteral("keep"))
                };
                var plan = new SeparatedValuesSchema().TryPlanSource("comma", request, path, true, 0);
                Assert.IsNotNull(plan.AcceptedPredicate);
                Assert.IsNull(plan.Int32ProbeFilterColumn);
                var context = RuntimeV2TestContexts.CreateExecutionContext(
                    allColumns: [new SchemaColumn("Service", 0, typeof(string))],
                    executionPlan: plan.ExecutionPlan, sourceRuntimeSettings: settings);
                var pipeline = new SeparatedValuesScanPipeline(
                    new SeparatedValuesParallelBlockScanPipeline(blockSize: 16), forceParallel: parallel);
                var source = SeparatedValuesNativeTestSource.Create<string>(path, ",", true, 0, context, pipeline);
                var error = Assert.ThrowsExactly<FormatException>(() => source.Chunks.ToArray());
                Assert.AreEqual(2L, error.Data[SeparatedValuesFieldConversionFailure.RecordNumberKey]);
                Assert.AreEqual(first ? 1 : 2, error.Data[SeparatedValuesFieldConversionFailure.ColumnOrdinalKey]);
            }
        }
        finally { File.Delete(path); }
    }
}
