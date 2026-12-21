using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System.Tests;

[TestClass]
public sealed class OrderMeasurements
{
    private const int Size = 20000;
    private const string Window = "select Sum(s.Value) over (order by s.Value rows between 1 preceding and current row) as Total from system.range(20000l) s";
    private const string Page = "select s.Value from system.range(20000l) s order by s.Value skip 4100 take 10";

    [TestMethod]
    public void RecompileWithDifferentFacts()
    {
        foreach (var sql in new[] { Page, Window })
        foreach (var ordered in new[] { true, false })
        {
            var schema = new Source(ordered);
            var plan = InstanceCreatorHelpers.InspectPhysicalPlan(sql, schema);
            Console.WriteLine(plan);
            if (sql == Page) Assert.AreEqual(!ordered, plan.Contains("PhysicalTopOffset"));
            if (sql == Window) Assert.AreEqual(ordered, plan.Contains("PhysicalStreamingWindow"));
            var expected = sql == Page ? Enumerable.Range(4100, 10).Select(i => (long)i).ToArray()
                : Enumerable.Range(0, Size).Select(i => i == 0 ? 0L : 2L * i - 1).ToArray();
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, schema);
            long Read(IReadOnlyRow row) => sql == Page ? row.GetValue<long>(0) : row.GetValue<long?>(0)!.Value;
            Assert.AreEqual(expected[0], Read(query.Run().First()));
            Console.WriteLine($"Delivered through first result: {schema.Rows} rows, {schema.Chunks} chunks.");
            Assert.AreEqual(1, schema.Disposals);
            if (ordered) Assert.IsTrue(schema.Rows < Size);
            else Assert.AreEqual(Size, schema.Rows);
            for (var pass = 0; pass < 2; pass++)
                CollectionAssert.AreEqual(expected, query.Run().Select(Read).ToArray());
            Assert.AreEqual(3, schema.Disposals);

            var name = (sql == Page ? "page" : "window") + (ordered ? "-ordered" : "-buffered");
            using var timed = InstanceCreatorHelpers.CompileWithoutSettings(sql, new Source(ordered, observe: false));
            ProviderMeasurement.Run(name + "-first", () => Read(timed.Run().First()), expected[0], 4);
            ProviderMeasurement.Run(name + "-total", () => timed.Run().Sum(Read), expected.Sum(), 4);
        }
    }

    [TestMethod]
    public void NonUniqueOrderIsInsufficientForTheWindow()
    {
        var schema = new Source(true, unique: false);
        var plan = InstanceCreatorHelpers.InspectPhysicalPlan(Window, schema);
        Assert.IsFalse(plan.Contains("PhysicalStreamingWindow"), plan);
        using var query = InstanceCreatorHelpers.CompileWithoutSettings(Window, schema);
        Assert.AreEqual(0L, query.Run().First().GetValue<long?>(0));
        Assert.AreEqual(Size, schema.Rows);
    }

    [TestMethod]
    public void LocallyOrderedChunksNeedGlobalSort()
    {
        const string sql = "select Value from system.range(4l) order by Value";
        using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, new Overlap());
        CollectionAssert.AreEqual(new long[] { 1, 2, 4, 5 }, query.Run().Select(r => r.GetValue<long>(0)).ToArray());
    }

    private sealed class Overlap : SystemSchema, ISchemaProvider
    {
        public ISchema GetSchema(string schema) => this;
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
            => SourcePlanResult.RejectAll(request);
        public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context, TArguments arguments)
            => EnsureSourceType<T, RangeItemEntity>(name, new ChunksSource());
    }

    private sealed class ChunksSource : RowSource<RangeItemEntity>
    {
        public override IEnumerable<IReadOnlyList<RangeItemEntity>> Chunks =>
            [[new() { Value = 1 }, new() { Value = 4 }], [new() { Value = 2 }, new() { Value = 5 }]];
    }

    private sealed class Source(bool ordered, bool unique = true, bool observe = true) : SystemSchema, ISchemaProvider
    {
        public int Rows, Chunks, Disposals;
        public ISchema GetSchema(string schema) => this;
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object[] parameters)
            => ordered ? base.TryPlanSource(name, request, parameters) with { GuaranteedOrderIsUnique = unique }
                : SourcePlanResult.RejectAll(request);

        public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context, TArguments arguments)
        {
            var source = base.GetRowSource<T, TArguments>(name, context, arguments);
            return observe ? new Observed<T>(source, this) : source;
        }
    }

    private sealed class Observed<T>(RowSource<T> inner, Source state) : RowSource<T>
    {
        public override IEnumerable<IReadOnlyList<T>> Chunks
        {
            get
            {
                try
                {
                    foreach (var chunk in inner.Chunks)
                    {
                        state.Rows += chunk.Count;
                        state.Chunks++;
                        yield return chunk;
                    }
                }
                finally { state.Disposals++; }
            }
        }
    }
}
