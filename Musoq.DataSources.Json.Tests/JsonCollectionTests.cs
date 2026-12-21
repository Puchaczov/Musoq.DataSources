using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;

namespace Musoq.DataSources.Json.Tests;

public partial class JsonTraversalMeasurements
{
    [TestMethod]
    public void CollectionTracksEmittedRowsAndRevertsWithoutLosingValues()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "[{\"keep\":1,\"name\":\"sample\",\"a\":1}]");
            var snapshot = JsonSchemaDiscovery.GetSnapshot(path);
            var plan = JsonSourcePlanner.Plan(snapshot, Request(["name", "keep", "a"]) with { Skip = 32, Take = 65 });
            Assert.AreEqual(32L, plan.ExecutionPlan.AcceptedSkip);
            var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan.ExecutionPlan);
            var shape = new QueryRowShape([new(0, 0, "name", typeof(string), true),
                new(1, 1, "keep", typeof(long?), true), new(2, 2, "a", typeof(long?), true)]);
            var sink = new Sink();
            Reader.Width = 3;
            using var processor = new JsonQueryRowProcessor<Result, Reader>(snapshot, context, shape, sink, null, default);
            for (var i = 0; i < 64; i++) processor.Process("""{"keep":1,"name":"old"}"""u8);
            Assert.IsFalse(processor.CollectsFields);
            var bytes = """{"keep":1,"name":"retained","a":9}"""u8.ToArray();
            processor.Process(bytes);
            Assert.IsTrue(processor.CollectsFields);
            Array.Clear(bytes);
            Assert.Throws<FormatException>(() => processor.Process("""{"keep":1,"a":"bad"}"""u8));
            for (var i = 0; i < 64; i++) processor.Process("""{"keep":0,"a":"bad"}"""u8);
            Assert.IsFalse(processor.CollectsFields);
            for (var i = 0; i < 31; i++) Assert.IsTrue(processor.Process("""{"keep":1}"""u8));
            Assert.IsFalse(processor.Process("""{"keep":1}"""u8));
            processor.Complete();
            Assert.AreEqual(65, sink.Rows.Count);
            Assert.AreEqual(new Result("retained", 10), sink.Rows[32]);
        }
        finally { File.Delete(path); }
    }
}
