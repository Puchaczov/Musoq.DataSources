using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.System;
using Musoq.DataSources.Tests.Common;
using Musoq.DataSources.Time;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.RepresentativeTests;

[TestClass]
public sealed class ReuseMeasurements
{
    internal const string Fixed = "select a.Value > all (select b.Value from system.range(6l) b) as Result from system.range(64l) a";
    internal const string Scalar = "select (select b.Value from system.range(6l) b where b.Value <= a.Value order by b.Value desc take 1) as Result from system.range(64l) a";
    internal const string Times = "select a.Value > all (select b.Second from time.interval('2000-01-01T00:00:00.0000000+00:00', '2000-01-01T00:00:05.0000000+00:00', 'seconds') b) as Result from system.range(64l) a";

    [TestMethod]
    public void CountIndependentReads()
    {
        foreach (var sql in new[] { Fixed, Scalar, Times })
        foreach (var allow in new[] { false, true })
        {
            var counter = new Reads();
            var provider = new Provider(allow, counter);
            var name = (sql == Fixed ? "range" : sql == Times ? "time" : "scalar") + (allow ? "-allowed" : "-denied");
            using var query = InstanceCreatorHelpers.CompileWithoutSettings(sql, provider);
            var values = query.Run().Select(r => r.ReadValue(0)).ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, 64).Select(i =>
                sql == Scalar ? (object)(long)Math.Min(5, i) : i > 5).ToArray(), values);
            Console.WriteLine($"{name} permitted={counter.Permitted} opens={counter.Opens} rows={counter.Rows} disposed={counter.Disposed}");
            Assert.AreEqual(allow, counter.Permitted);
            Assert.AreEqual(sql == Fixed && allow ? 1 : 64, counter.Opens);
            Assert.AreEqual(counter.Opens * 6, counter.Rows);
            Assert.AreEqual(counter.Opens, counter.Disposed);
            ProviderMeasurement.Profile(sql, new Provider(allow, null));
            using var timed = InstanceCreatorHelpers.CompileWithoutSettings(sql, new Provider(allow, null));
            ProviderMeasurement.Run(name, () => sql == Scalar
                ? timed.Run().Sum(r => r.GetValue<long?>(0)!.Value)
                : timed.Run().Count(r => r.GetValue<bool?>(0) == true), sql == Scalar ? 305 : 58, 2);
        }
    }

    internal sealed class Reads
    {
        internal int Opens, Disposed, Rows;
        internal bool Permitted;
        internal Action? BeforeRead;
        internal RowSource<T> Track<T>(RowSource<T> inner)
        {
            Interlocked.Increment(ref Opens);
            return new Observed<T>(inner, this);
        }
    }

    private sealed class Observed<T>(RowSource<T> inner, Reads reads) : RowSource<T>
    {
        public override IEnumerable<IReadOnlyList<T>> Chunks
        {
            get
            {
                try
                {
                    reads.BeforeRead?.Invoke();
                    foreach (var chunk in inner.Chunks)
                    {
                        Interlocked.Add(ref reads.Rows, chunk.Count);
                        yield return chunk;
                    }
                }
                finally { Interlocked.Increment(ref reads.Disposed); }
            }
        }
    }

    internal sealed class Provider(bool allow, Reads? reads) : SystemSchema, ISchemaProvider
    {
        public ISchema GetSchema(string schema) => schema == "#time" ? new Interval(allow, reads) : this;
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
            => Permit(base.TryPlanSource(name, request, parameters), request, allow, reads);
        public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context, TArguments arguments)
        {
            var source = base.GetRowSource<T, TArguments>(name, context, arguments);
            return context.Plan.Identity.Alias == "b" && reads != null ? reads.Track(source) : source;
        }
    }

    private sealed class Interval(bool allow, Reads? reads) : TimeSchema
    {
        public override SourcePlanResult TryPlanSource(string name, SourcePlanRequest request, params object?[] parameters)
            => Permit(base.TryPlanSource(name, request, parameters), request, allow, reads);
        public override RowSource<T> GetRowSource<T, TArguments>(string name, SourceExecutionContext context, TArguments arguments)
        {
            var source = base.GetRowSource<T, TArguments>(name, context, arguments);
            return reads == null ? source : reads.Track(source);
        }
    }

    private static SourcePlanResult Permit(SourcePlanResult plan, SourcePlanRequest request, bool allow, Reads? reads)
    {
        if (request.Identity.Alias != "b") return plan;
        if (reads != null)
        {
            Assert.AreEqual(plan.Replayability, plan.ExecutionPlan.Replayability);
            reads.Permitted = allow && plan.EnumerationReuseKey != null;
        }
        return allow ? plan : plan with { EnumerationReuseKey = null };
    }
}
