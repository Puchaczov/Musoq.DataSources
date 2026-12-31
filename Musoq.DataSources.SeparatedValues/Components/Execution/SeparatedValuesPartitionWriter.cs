#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.SeparatedValues.Components.Execution;

// The producer requests private partitions. Only the ordered coordinator commits or consumes serial rows.
internal sealed class SeparatedValuesPartitionWriter<TRow>(
    IOrderedPartitionConsumer<TRow> consumer, int maximumParallelism, CancellationToken token, bool mayBufferValues)
    : IChunkWriter<TRow>, IRowPartition<TRow>, IDisposable
{
    // Narrow records can fill a consumer's ordered buffers long before the encoded-byte
    // limit is reached. Leave room for group and page overhead alongside 36 MiB of
    // 64-bit values. The consumer still enforces its own hard limit and replay policy.
    internal const int MaximumPendingRows = 36 * 1024 * 1024 / sizeof(double);
    private const int RowsPerPermit = 16 * 1024;
    private const int Capacity = MaximumPendingRows / RowsPerPermit;
    private readonly SemaphoreSlim? _window = mayBufferValues ? new(Capacity, Capacity) : null;
    private volatile bool _serial;

    public CancellationToken CancellationToken => token;

    public int MaximumParallelism => maximumParallelism;

    internal bool HasPendingRowLimit => _window is not null;

    public async ValueTask<IRowPartition<TRow>?> BeginBlockAsync(long rows, CancellationToken token)
    {
        if (_serial)
            return null;
        if (_window is null)
            return consumer.CreatePartition();

        // Only the producer acquires permits. The ordered coordinator releases whole blocks,
        // so no two partial acquisitions can wait on one another.
        var acquired = 0;
        try
        {
            var permits = Permits(rows);
            while (acquired < permits)
            {
                await _window.WaitAsync(token).ConfigureAwait(false);
                acquired++;
            }

            // An earlier block may have entered replay while this one was waiting.
            if (!_serial)
            {
                var partition = consumer.CreatePartition();
                acquired = 0;
                return partition;
            }

            return null;
        }
        finally
        {
            if (acquired > 0)
                _window.Release(acquired);
        }
    }

    public void EndBlock(long rows) => _window?.Release(Permits(rows));

    public void Dispose() => _window?.Dispose();

    private static int Permits(long rows) =>
        1 + ((int)Math.Clamp(rows, 1, MaximumPendingRows) - 1) / RowsPerPermit;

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
