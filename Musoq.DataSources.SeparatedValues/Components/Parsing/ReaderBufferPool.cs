#nullable enable

using System;
using System.Buffers;
using System.Numerics;
using System.Threading;

namespace Musoq.DataSources.SeparatedValues.Components.Parsing;

// Query workers can end before the next scan starts. Keep at most one buffer
// per size across workers, less than 2 MiB in total. Concurrent leases and
// large records continue to use the shared pool.
internal sealed class ReaderBufferPool
{
    private const int MinimumSize = 4096;
    private const int MaximumSize = 1024 * 1024;
    private readonly byte[]?[] _available = new byte[BitOperations.Log2(MaximumSize) + 1][];

    internal byte[] Rent(int size)
    {
        if (size is >= MinimumSize and <= MaximumSize && BitOperations.IsPow2(size))
        {
            var cached = Interlocked.Exchange(ref _available[BitOperations.Log2((uint)size)], null);
            if (cached is not null)
                return cached;
        }

        return ArrayPool<byte>.Shared.Rent(size);
    }

    internal void Return(byte[] buffer)
    {
        if (buffer.Length is >= MinimumSize and <= MaximumSize && BitOperations.IsPow2(buffer.Length) &&
            Interlocked.CompareExchange(ref _available[BitOperations.Log2((uint)buffer.Length)], buffer, null) is null)
            return;

        ArrayPool<byte>.Shared.Return(buffer);
    }
}
