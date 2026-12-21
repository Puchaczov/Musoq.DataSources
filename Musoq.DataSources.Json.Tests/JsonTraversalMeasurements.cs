using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Json.Tests;

[TestClass]
public partial class JsonTraversalMeasurements
{
    private readonly record struct Result(string Name, long Total);

    private sealed class Sink : IChunkWriter<Result>
    {
        public CancellationToken CancellationToken => default;
        public List<Result> Rows { get; } = [];
        public void Write(IReadOnlyList<Result> chunk) => Rows.AddRange(chunk);
    }

    private readonly struct Reader : IQueryRowMaterializer<Result>
    {
        [ThreadStatic] public static int Width;

        public static Result Materialize<T>(scoped ref T reader)
            where T : IQuerySourceFieldReader, allows ref struct
        {
            long sum = 0;
            for (var i = 1; i < Width; i++) sum += reader.Read<long?>(i) ?? 0;
            return new Result(reader.Read<string>(0), sum);
        }
    }

    private static SourcePlanRequest Request(string[] names) => SourcePlanRequest.Empty(SourceIdentity.Empty) with
    {
        RequiredColumns = names.Select(name => new SourceColumnRef(name)).ToArray(),
        Predicate = new SourcePredicateComparison(SourcePredicateComparisonOperator.Equal,
            new SourcePredicateColumn(new("keep")), new SourcePredicateLiteral(1L))
    };

    [TestMethod]
    public void WideRecords()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string scalars = "\"a\":1,\"b\":2,\"c\":3,\"d\":4,\"e\":5,\"f\":6,";
            var nested = "\"unused\":[{\"items\":[" + string.Join(",", Enumerable.Range(1, 80)) + "]}],";
            var body = new string('x', 768);
            var fields = nested + scalars + "\"name\":\"" + body + "\\nend\"";
            File.WriteAllText(path, "[{\"keep\":1," + fields + "}]");
            var snapshot = JsonSchemaDiscovery.GetSnapshot(path);
            foreach (var first in new[] { true, false })
            foreach (var rate in new[] { 0, 1, 50, 100 })
            {
                byte[] Encode(int value)
                {
                    var key = $"\"keep\":{value}";
                    return Encoding.UTF8.GetBytes("{" + (first ? key + "," + fields : fields + "," + key) + "}");
                }
                var yes = Encode(1);
                var no = Encode(0);
                var input = Enumerable.Range(0, 200).Select(i => i * 37 % 100 < rate ? yes : no).ToArray();
                foreach (var width in new[] { 1, 2, 3, 8 })
                {
                    var names = new[] { "name", "keep", "a", "b", "c", "d", "e", "f" }.Take(width).ToArray();
                    var plan = JsonSourcePlanner.Plan(snapshot, Request(names));
                    Assert.IsNotNull(plan.AcceptedPredicate);
                    var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan);
                    var shape = new QueryRowShape(names.Select((n, i) =>
                        new QueryRowField(i, i, n, i == 0 ? typeof(string) : typeof(long?), true)).ToArray());
                    var name = $"json-{(first ? "first" : "last")}-{rate:D3}-{width}";
                    Reader.Width = width;
                    var sink = new Sink();
                    long Run(bool preview)
                    {
                        sink.Rows.Clear();
                        using var processor = new JsonQueryRowProcessor<Result, Reader>(snapshot, context, shape, sink, null, default);
                        foreach (var row in input)
                        {
                            processor.Process(row);
                            if (preview) { processor.Complete(); if (sink.Rows.Count != 0) break; }
                        }
                        processor.Complete();
                        return sink.Rows.Count;
                    }
                    var total = width == 1 ? 0 : 1 + (width - 1) * (width - 2) / 2;
                    Assert.AreEqual(rate * 2L, Run(false));
                    Assert.IsTrue(sink.Rows.All(row => row.Name == body + "\nend" && row.Total == total));
                    ProviderMeasurement.Run(name, () => Run(false), rate * 2L, 4);
                    if (rate == 100) ProviderMeasurement.Run(name + "-first", () => Run(true), 1, 64);
                }
            }
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void ReplacementsAndNulls()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[{\"keep\":1,\"name\":\"sample\",\"a\":1}]");
            var snapshot = JsonSchemaDiscovery.GetSnapshot(path);
            string[] names = ["name", "keep", "a"];
            var plan = JsonSourcePlanner.Plan(snapshot, Request(names));
            var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan);
            var sink = new Sink();
            var shape = new QueryRowShape([new(0, 0, "name", typeof(string), true),
                new(1, 1, "keep", typeof(long?), true), new(2, 2, "a", typeof(long?), true)]);
            Reader.Width = 3;
            using var processor = new JsonQueryRowProcessor<Result, Reader>(snapshot, context, shape, sink, null, default);
            for (var i = 0; i < 128; i++) processor.Process("""{"keep":1,"name":"old"}"""u8);
            processor.Process("""{"keep":0,"name":"old","keep":1,"name":"new"}"""u8);
            processor.Process("""{"keep":1,"name":"early","keep":0}"""u8);
            processor.Process("""{"keep":1,"na\u006de":"last","a":3}"""u8);
            processor.Process("""{"keep":1,"name":null}"""u8);
            processor.Process("""{"keep":1}"""u8);
            processor.Complete();
            CollectionAssert.AreEqual(new[] { new Result("new", 1), new Result("last", 4), new Result(null, 1),
                new Result(null, 1) }, sink.Rows.Skip(128).ToArray());
            Assert.Throws<System.Text.Json.JsonException>(() => processor.Process("""{"keep":1,"a":[}"""u8));
        }
        finally { File.Delete(path); }
    }
}
