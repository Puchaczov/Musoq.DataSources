#nullable enable

using System.Collections.Generic;
using System.Threading;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.SeparatedValues.Components.Execution;

// The producer requests private partitions. Only the ordered coordinator commits or consumes serial rows.
internal sealed class SeparatedValuesPartitionWriter<TRow>(
    IOrderedPartitionConsumer<TRow> consumer, int maximumParallelism, CancellationToken token)
    : IChunkWriter<TRow>, IRowPartition<TRow>
{
    private volatile bool _serial;

    public CancellationToken CancellationToken => token;

    public int MaximumParallelism => maximumParallelism;

    public IRowPartition<TRow>? BeginBlock() => _serial ? null : consumer.CreatePartition();

    public bool TryCommit(IRowPartition<TRow> partition)
    {
        if (_serial)
            return false;
        if (consumer.TryCommit(partition))
            return true;
        _serial = true;
        return false;
    }

    // Already in-flight speculative blocks are replayed from their original byte buffers.
    public bool TryAdd(scoped in TRow row)
    {
        consumer.ConsumeSerial(in row);
        return true;
    }

    // Blocks started after a rejection follow the normal ordered chunk pipeline.
    public void Write(IReadOnlyList<TRow> rows)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            if ((index & 1023) == 0)
                token.ThrowIfCancellationRequested();
            consumer.ConsumeSerial(rows[index]);
        }
    }
}
