#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
    public void PartitionConsumer_CancellationAndCallbackFailureReleaseAllPermits()
    {
        WithGeneratedCsv(20000, path =>
        {
            var budget = new SeparatedValuesOutputMemoryBudget(128 * 1024, 1024);
            var source = PartitionSource(path, budget);
            using var stop = new CancellationTokenSource();
            var cancel = new IndexConsumer(-1, stop.Cancel);
            Assert.Throws<OperationCanceledException>(() => source.TryConsumePartitions(cancel, 3, stop.Token));
            Assert.AreEqual(0L, budget.CurrentReservedBytes);

            var error = new OverflowException();
            var fail = new IndexConsumer(-1, () => throw error);
            var thrown = Assert.ThrowsExactly<OverflowException>(() =>
                PartitionSource(path, budget).TryConsumePartitions(fail, 3, CancellationToken.None));
            Assert.AreSame(error, thrown);
            Assert.AreEqual(0L, budget.CurrentReservedBytes);
        });
    }

    private static SeparatedValuesPartitionSource<IndexRow, IndexMaterializer> PartitionSource(
        string path, SeparatedValuesOutputMemoryBudget budget, string degree = "4", long? take = null)
    {
        var plan = Plan(path, null, [new SourceColumnRef("Index")], take);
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
