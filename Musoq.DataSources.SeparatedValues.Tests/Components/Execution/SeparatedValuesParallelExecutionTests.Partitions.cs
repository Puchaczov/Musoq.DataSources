#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Sources;
using Musoq.DataSources.SeparatedValues.Tests.Infrastructure;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using IndexRow = Musoq.DataSources.SeparatedValues.Tests.Infrastructure.TestRow1<long>;
using IndexMaterializer = Musoq.DataSources.SeparatedValues.Tests.Infrastructure.SeparatedValuesNativeTestSource.TestRow1Materializer<long>;

namespace Musoq.DataSources.SeparatedValues.Tests.Components.Execution;

public partial class SeparatedValuesParallelExecutionTests
{
    [TestMethod]
    public async Task PartitionWindow_MergeableStatesKeepTheOriginalBlockDepth()
    {
        var sink = new IndexConsumer(-1);
        using var writer = new SeparatedValuesPartitionWriter<IndexRow>(sink, 8, CancellationToken.None, false);
        for (var index = 0; index < 8; index++)
        {
            var result = writer.BeginBlockAsync(long.MaxValue, CancellationToken.None);
            Assert.IsTrue(result.IsCompletedSuccessfully);
            Assert.IsNotNull(await result);
        }
        Assert.AreEqual(8, sink.Created);
        for (var index = 0; index < 8; index++)
            writer.EndBlock(long.MaxValue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PartitionWindow_WaitsBeforeCreatingMorePartialState(bool reject)
    {
        var sink = new IndexConsumer(reject ? 0 : -1);
        using var writer = new SeparatedValuesPartitionWriter<IndexRow>(sink, 24, CancellationToken.None, true);
        const int half = SeparatedValuesPartitionWriter<IndexRow>.MaximumPendingRows / 2;
        var first = await writer.BeginBlockAsync(half, CancellationToken.None);
        Assert.IsNotNull(first);
        Assert.AreEqual(!reject, first.TryAdd(new IndexRow(0)));
        var second = await writer.BeginBlockAsync(half, CancellationToken.None);
        Assert.IsNotNull(second);
        var waiting = writer.BeginBlockAsync(1, CancellationToken.None).AsTask();

        Assert.IsFalse(waiting.IsCompleted);
        Assert.AreEqual(2, sink.Created);
        Assert.AreEqual(!reject, writer.TryCommit(first));
        writer.EndBlock(half);
        var next = await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(!reject, next is not null);
        Assert.AreEqual(reject ? 2 : 3, sink.Created);
        writer.EndBlock(half);
        if (next is not null)
            writer.EndBlock(1);
    }

    [TestMethod]
    public async Task PartitionWindow_CancellationReturnsPartiallyAcquiredPermits()
    {
        var sink = new IndexConsumer(-1);
        using var writer = new SeparatedValuesPartitionWriter<IndexRow>(sink, 8, CancellationToken.None, true);
        using var stop = new CancellationTokenSource();
        _ = await writer.BeginBlockAsync(1, stop.Token);
        var blocked = writer.BeginBlockAsync(long.MaxValue, stop.Token).AsTask();
        Assert.IsFalse(blocked.IsCompleted);
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => blocked);
        writer.EndBlock(1);

        var exclusive = await writer.BeginBlockAsync(long.MaxValue, CancellationToken.None)
            .AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNotNull(exclusive);
        Assert.AreEqual(2, sink.Created);
        writer.EndBlock(long.MaxValue);
    }

    [TestMethod]
    [DataRow(0, -1)]
    [DataRow(10, -1)]
    [DataRow(5, -1)]
    [DataRow(5, 1500)]
    [DataRow(5, 1505)]
    [DataRow(5, 19999)]
    public void FilteredPartitions_ApplyNonProjectedPredicateInOrderIncludingReplay(int minimum, int rejectAt)
    {
        WithGeneratedCsv(20000, path =>
        {
            var budget = new SeparatedValuesOutputMemoryBudget(128 * 1024, 1024);
            var source = PartitionSource(path, budget, predicate: GreaterThanOrEqual("Group", minimum));
            var sink = new IndexConsumer(rejectAt);
            Assert.IsTrue(source.TryConsumePartitions(sink, 3, CancellationToken.None));

            var expected = Enumerable.Range(0, 20000).Where(i => i % 10 >= minimum).Select(i => (long)i).ToArray();
            CollectionAssert.AreEqual(expected, sink.Values);
            Assert.IsTrue(sink.Committed > 1);
            Assert.AreEqual(expected.Contains(rejectAt), sink.Replayed > 0);
            Assert.AreEqual(0L, budget.CurrentReservedBytes);
        });
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(1500)]
    [DataRow(19999)]
    public void PartitionConsumer_PreservesEveryRowAcrossReplay(long rejectAt)
    {
        WithGeneratedCsv(20000, path =>
        {
            var budget = new SeparatedValuesOutputMemoryBudget(128 * 1024, 1024);
            var source = PartitionSource(path, budget);
            var sink = new IndexConsumer(rejectAt);
            Assert.IsTrue(source.TryConsumePartitions(sink, 3, CancellationToken.None));
            CollectionAssert.AreEqual(Enumerable.Range(0, 20000).Select(i => (long)i).ToArray(), sink.Values);
            if (rejectAt < 0)
            {
                Assert.IsTrue(sink.Committed > 1);
                Assert.AreEqual(0, sink.Replayed);
            }
            else
            {
                Assert.IsTrue(sink.Replayed >= 20000 - rejectAt);
                if (rejectAt >= 1500)
                    Assert.IsTrue(sink.Committed > 0);
            }
            Assert.IsTrue(budget.HighWaterBytes > 0);
            Assert.AreEqual(0L, budget.CurrentReservedBytes);
        });
    }

    [TestMethod]
    public void PartitionConsumer_DeclinesBeforeReadingAndLeavesChunksAvailable()
    {
        WithGeneratedCsv(100, path =>
        {
            var budget = new SeparatedValuesOutputMemoryBudget(128 * 1024, 1024);
            var sink = new IndexConsumer(-1);
            foreach (var source in new[]
            {
                PartitionSource(path, budget, "1"),
                PartitionSource(path, budget, take: 100)
            })
            {
                Assert.IsFalse(source.TryConsumePartitions(sink, 3, CancellationToken.None));
                Assert.AreEqual(0, sink.Created);
                Assert.AreEqual(100, source.Chunks.Sum(chunk => chunk.Count));
            }
        });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void PartitionConsumer_CancellationAndCallbackFailureReleaseAllPermits(bool filtered)
    {
        WithGeneratedCsv(20000, path =>
        {
            var budget = new SeparatedValuesOutputMemoryBudget(128 * 1024, 1024);
            var predicate = filtered ? GreaterThanOrEqual("Group", 5) : null;
            var source = PartitionSource(path, budget, predicate: predicate);
            using var stop = new CancellationTokenSource();
            var cancel = new IndexConsumer(-1, stop.Cancel);
            Assert.Throws<OperationCanceledException>(() => source.TryConsumePartitions(cancel, 3, stop.Token));
            Assert.AreEqual(0L, budget.CurrentReservedBytes);

            var error = new OverflowException();
            var fail = new IndexConsumer(-1, () => throw error);
            var thrown = Assert.ThrowsExactly<OverflowException>(() =>
                PartitionSource(path, budget, predicate: predicate).TryConsumePartitions(fail, 3, CancellationToken.None));
            Assert.AreSame(error, thrown);
            Assert.AreEqual(0L, budget.CurrentReservedBytes);
        });
    }

    private static SeparatedValuesPartitionSource<IndexRow, IndexMaterializer> PartitionSource(
        string path, SeparatedValuesOutputMemoryBudget budget, string degree = "4", long? take = null,
        SourcePredicateExpression? predicate = null)
    {
        var plan = Plan(path, predicate, [new SourceColumnRef("Index")], take);
        var context = Context(plan, MaximumParallelism(degree));
        var pipeline = new SeparatedValuesScanPipeline(new SeparatedValuesParallelBlockScanPipeline(
            blockSize: 4096, outputMemoryBudget: budget));
        var rows = SeparatedValuesNativeTestSource.Create<long>(path, ",", true, 0, context, pipeline);
        return new((SeparatedValuesQueryRowSource<IndexRow, IndexMaterializer>)rows, CancellationToken.None);
    }

    private sealed class IndexConsumer(long rejectAt, Action? onCommit = null) : IOrderedPartitionConsumer<IndexRow>
    {
        private int _created;
        public int Created => _created;
        public int Committed { get; private set; }
        public int Replayed { get; private set; }
        public List<long> Values { get; } = [];

        public IRowPartition<IndexRow> CreatePartition()
        {
            Interlocked.Increment(ref _created);
            return new Partial(rejectAt);
        }

        public bool TryCommit(IRowPartition<IndexRow> partition)
        {
            onCommit?.Invoke();
            var partial = (Partial)partition;
            if (partial.Rejected)
                return false;
            Committed++;
            Values.AddRange(partial.Rows);
            return true;
        }

        public void ConsumeSerial(scoped in IndexRow row)
        {
            Replayed++;
            Values.Add(row.Item0);
        }

        private sealed class Partial(long stopAt) : IRowPartition<IndexRow>
        {
            public bool Rejected { get; private set; }
            public List<long> Rows { get; } = [];

            public bool TryAdd(scoped in IndexRow row)
            {
                if (Rejected)
                    throw new InvalidOperationException("The worker continued after rejection.");
                if (row.Item0 == stopAt)
                {
                    Rejected = true;
                    return false;
                }

                Rows.Add(row.Item0);
                return true;
            }
        }
    }
}
