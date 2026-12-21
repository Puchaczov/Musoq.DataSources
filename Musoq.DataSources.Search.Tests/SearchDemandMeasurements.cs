#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Traversal;
using Musoq.DataSources.Search.Sources;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Search.Tests;

[TestClass]
public sealed class SearchDemandMeasurements
{
    private sealed class Work
    {
        public int Reads;
        public int Bytes;
        public int Active;
        public readonly SearchScopeCounters Scope = new();
        public string Snapshot() => $"{Scope.FilesConsidered},{Scope.ContentOpenAttempts},{Reads},{Bytes},{Active}";
    }

    private sealed class Blocks(Work work, string shape, int hits) : TextReader
    {
        private int _index;
        private static readonly string Empty = new('x', 2047);
        private readonly string _matches = string.Concat(Enumerable.Repeat("TODO\n", hits));
        private bool _disposed;

        public override int Read(char[] buffer, int index, int count)
        {
            if (_index == 32) return 0;
            var hit = shape switch
            {
                "early" => _index == 0,
                "sparse" => _index % 3 == 0,
                "late" => _index == 31,
                "dense" => true,
                _ => false
            };
            _index++;
            var block = hit ? _matches : Empty;
            block.CopyTo(0, buffer, index, block.Length);
            if (!hit) buffer[index + block.Length] = '\n';
            var size = block.Length + (hit ? 0 : 1);
            Interlocked.Increment(ref work.Reads);
            Interlocked.Add(ref work.Bytes, size);
            return size;
        }

        protected override void Dispose(bool disposing)
        {
            if (!_disposed) Interlocked.Decrement(ref work.Active);
            _disposed = true;
            base.Dispose(disposing);
        }
    }

    [TestMethod]
    public void DeliveryAndShutdown()
    {
        var root = Directory.CreateTempSubdirectory("search-demand-");
        try
        {
            for (var i = 0; i < 4; i++) File.WriteAllText(Path.Combine(root.FullName, $"{i}.txt"), "synthetic");
            foreach (var regex in new[] { false, true })
            foreach (var workers in new[] { 1, 2 })
            foreach (var order in Enum.GetValues<SearchFileOutputOrder>())
            foreach (var (shape, take) in new (string, int?)[]
                     { ("early", 1), ("early", 10), ("sparse", 10), ("late", 1), ("absent", 1), ("dense", null), ("full", null) })
            {
                var name = $"demand-{regex}-{workers}-{order}-{shape}-{take}";
                var path = workers == 1 ? Path.Combine(root.FullName, "0.txt") : root.FullName;
                var request = regex ? SearchRequest.CreateRegex(path, "T[O]DO") : SearchRequest.Create(path, "TODO");
                var options = new SearchFileParallelOptions(workers, workers * 2, 1, outputOrder: order);
                var plan = new SourceExecutionPlan { Identity = new("search","matches","demand","m"), AcceptedTake = take };
                var context = RuntimeV2TestContexts.CreateExecutionContext(executionPlan: plan);
                var hits = shape == "dense" ? 350 : shape == "sparse" ? 1 : take ?? 1;
                var phases = new (long First, long Disposed, long End)[64];
                var reads = 0;
                long Read(bool snapshot)
                {
                    var work = new Work();
                    var source = new SearchMatchesSource(request, context, _ =>
                    {
                        Interlocked.Increment(ref work.Active);
                        return new Blocks(work, shape == "full" ? "sparse" : shape, hits);
                    }, work.Scope, options);
                    var start = Stopwatch.GetTimestamp();
                    var rows = 0;
                    long first = -1;
                    using (var chunks = source.Chunks.GetEnumerator())
                    {
                        while (chunks.MoveNext())
                        {
                            if (first < 0) first = Stopwatch.GetElapsedTime(start).Ticks;
                            rows += shape == "dense" ? 1 : chunks.Current.Count;
                            if (shape == "dense" || rows == take) break;
                        }
                        if (snapshot) Console.WriteLine($"work,{name},demand,{work.Snapshot()}");
                        if (rows == take && chunks.MoveNext()) throw new InvalidOperationException("Extra chunk");
                    }
                    var disposed = Stopwatch.GetElapsedTime(start).Ticks;
                    if (snapshot) Console.WriteLine($"work,{name},disposed,{work.Snapshot()}");
                    if (!SpinWait.SpinUntil(() => source.LastExecution != null, TimeSpan.FromSeconds(10)))
                        throw new TimeoutException("Search did not terminate");
                    var stopped = Stopwatch.GetElapsedTime(start).Ticks;
                    if (work.Active != 0) throw new InvalidOperationException("Reader leaked");
                    if (snapshot)
                    {
                        Console.WriteLine($"work,{name},stopped,{work.Snapshot()},{source.LastExecution!.Outcome}");
                        if (take.HasValue && rows == take)
                        {
                            Assert.AreEqual(SearchOutcome.QuerySatisfied, source.LastExecution.Outcome);
                            Assert.IsFalse(source.LastExecution.CountsExact);
                        }
                    }
                    if (!snapshot) phases[reads++] = (first, disposed, stopped);
                    return rows;
                }

                var expected = shape switch { "absent" => 0, "full" => workers == 1 ? 11 : 44, _ => take ?? 1 };
                Assert.AreEqual((long)expected, Read(true));
                if (order == SearchFileOutputOrder.CompletionOrder && workers == 1)
                {
                    ProviderMeasurement.Run(name, () => Read(false), expected, 3);
                    foreach (var phase in phases.Take(reads).TakeLast(30))
                        Console.WriteLine($"latency,{name},{phase.First},{phase.Disposed},{phase.End}");
                }
            }
        }
        finally { root.Delete(true); }
    }
}
