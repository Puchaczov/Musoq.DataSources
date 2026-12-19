#nullable enable

using System;
using System.Buffers;
using System.IO;
using System.Threading;

using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Execution;
using Musoq.DataSources.Search.Components.Text;

namespace Musoq.DataSources.Search.Components.Traversal;

/// <summary>
///     One pooled byte snapshot used by the small-file adaptive path. The
///     snapshot owns both its process-wide memory credits and its pooled array.
/// </summary>
internal sealed class SearchSmallFileBuffer : IDisposable
{
    internal const long MaximumBytes = 4L * 1024 * 1024;
    private byte[]? _array;
    private readonly long _creditedBytes;

    private SearchSmallFileBuffer(byte[] array, int length, long creditedBytes)
    {
        _array = array;
        Length = length;
        _creditedBytes = creditedBytes;
    }

    public byte[] Array => Volatile.Read(ref _array) ?? throw new ObjectDisposedException(nameof(SearchSmallFileBuffer));

    public int Length { get; }

    internal static SearchSmallFileBuffer? Observe(
        string path, CancellationToken token, bool sharedPrefix, bool classify, SearchEncodingMode encoding,
        SearchResourceBudget budget, bool candidateReserved, out SearchFileBudget fileBudget,
        out SearchSourceObservation observation, out SearchSharedTextPrefix? shared)
    {
        FileStream? content = null;
        observation = sharedPrefix ? default : SearchSourceObservation.Capture(path, token, classify, out content);
        using (content)
        {
            fileBudget = budget.BeginFile(path, candidateReserved);
            shared = sharedPrefix ? SearchSharedTextPrefix.Capture(path, encoding, fileBudget, token) : null;
            SearchTestHooks.AfterObservation(path);
            if (shared is null)
                fileBudget.ReserveBytes(observation.Length);
            return content is null ? null : Read(content, path, observation.Length, token);
        }
    }

    private static SearchSmallFileBuffer Read(
        FileStream stream,
        string path,
        long expectedLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (expectedLength < 0 || expectedLength > MaximumBytes)
            throw new ArgumentOutOfRangeException(nameof(expectedLength));

        SearchTestHooks.BeforeContentOpen(path);
        var length = checked((int)expectedLength);
        var creditedBytes = Math.Max(1L, expectedLength);
        SearchMemoryCreditGate.Acquire(creditedBytes, cancellationToken);
        byte[]? array = null;
        try
        {
            array = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
            var offset = 0;
            while (offset < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = stream.Read(array, offset, length - offset);
                if (read == 0)
                    throw new SearchSourceChangedException(path);

                offset = checked(offset + read);
            }

            if (stream.ReadByte() >= 0)
                throw new SearchSourceChangedException(path);

            return new SearchSmallFileBuffer(array, length, creditedBytes);
        }
        catch
        {
            if (array is not null)
                ArrayPool<byte>.Shared.Return(array);
            SearchMemoryCreditGate.Release(creditedBytes);
            throw;
        }
    }

    public void Dispose()
    {
        var array = Interlocked.Exchange(ref _array, null);
        if (array is null)
            return;

        ArrayPool<byte>.Shared.Return(array);
        SearchMemoryCreditGate.Release(_creditedBytes);
    }
}
