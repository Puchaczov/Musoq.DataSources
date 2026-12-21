using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Planning;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;
using Musoq.DataSources.Structured;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Tests;

[TestClass]
public class CsvBodyMeasurements
{
    [TestMethod]
    public void ReadWideRecords()
    {
        foreach (var first in new[] { true, false })
        foreach (var format in new[] { "mixed", "escaped", "plain" })
        foreach (var stride in new[] { 32, 1 })
            Check(first, format, stride);
    }

    private static void Check(bool first, string format, int stride)
    {
        var name = $"body-{format}-{(first ? "first" : "last")}-{stride}";
        var header = first ? "ServiceName,Body,TraceId" : "Body,ServiceName,TraceId";
        var records = new List<byte[]>();
        var expected = new List<string>();
        var text = new StringBuilder(header).Append('\n');
        for (var i = 0; i < 256; i++)
        {
            var service = i % stride == 0 ? "frontend" : "payment";
            var body = i + new string('x', 2048) + (format == "escaped" ? "\"é\nend" : "");
            var encoded = format == "escaped" ? "\"" + body.Replace("\"", "\"\"") + "\"" : body;
            var trace = format == "mixed" ? "\"a\"\"b\"" : "a";
            var line = (first ? $"{service},{encoded}" : $"{encoded},{service}") + "," + trace;
            text.Append(line).Append('\n');
            records.Add(Encoding.UTF8.GetBytes(line));
            if (i % stride == 0) expected.Add(body);
        }

        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, text.ToString());
            var request = SourcePlanRequest.Empty(SourceIdentity.Empty) with
            {
                RequiredColumns = [new("Body")],
                Predicate = new SourcePredicateComparison(SourcePredicateComparisonOperator.Equal,
                    new SourcePredicateColumn(new("ServiceName")), new SourcePredicateLiteral("frontend"))
            };
            var plan = new SeparatedValuesSchema().TryPlanSource("comma", request, path, true, 0);
            Assert.IsNotNull(plan.AcceptedPredicate);
            Assert.IsNull(plan.ResidualPredicate);
            var contract = SeparatedValuesSourceContract.From(plan.ExecutionPlan);
            var layout = (StructuredExecutionLayout)plan.ExecutionPlan.Properties![SeparatedValuesPlanning.LayoutPropertyName]!;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                allColumns: [new SchemaColumn("Body", 0, typeof(string))], executionPlan: plan.ExecutionPlan,
                sourceRuntimeSettings: new Dictionary<string, string> { ["separatedvalues.max_parallelism"] = "4" });
            var shape = SeparatedValuesNativeTestSource.CreateShape(context, typeof(string));
            Assert.IsTrue(SeparatedValuesQueryShapeMapping.TryCreate(contract, layout, context.AllColumns,
                shape, out var mapping, out var reason), reason);
            var program = SeparatedValuesRecordProgram.CompileQuery(contract, context, mapping!);
            long Read()
            {
                using var kernel = program.CreateExecutor();
                var projector = kernel.CreateQueryProjector<TestRow1<string>,
                    SeparatedValuesNativeTestSource.TestRow1Materializer<string>>();
                long sum = 0;
                foreach (var bytes in records)
                {
                    var record = new SeparatedValuesUtf8Record(bytes, (byte)',', 0, bytes.Length);
                    if (format == "plain" ? kernel.PrepareUnquoted(record, (byte)',', 1) : kernel.Prepare(record, 1))
                        sum += projector.Materialize(record, 1).Item0.Length;
                }
                return sum;
            }

            ProviderMeasurement.Run(name, Read, expected.Sum(b => b.Length), 12);
            foreach (var parallel in new[] { false, true })
            {
                var pipeline = parallel ? new SeparatedValuesScanPipeline(
                    new SeparatedValuesParallelBlockScanPipeline(), forceParallel: true) : new SeparatedValuesScanPipeline();
                var source = SeparatedValuesNativeTestSource.Create<string>(path, ",", true, 0, context, pipeline);
                var chunks = source.Chunks;
                using var owner = (IDisposable)chunks;
                CollectionAssert.AreEqual(expected, chunks.SelectMany(c => c).Select(r => r.Item0).ToArray(), name);
            }
        }
        finally { File.Delete(path); }
    }
}
