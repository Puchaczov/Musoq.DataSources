#nullable enable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.Common;

internal class ProviderRowSource<T>(RowSource<T> source, ProviderDiagnostics diagnostics,
    CancellationToken cancellationToken) : RowSource<T>
{
    protected ProviderDiagnostics Diagnostics => diagnostics;
    protected CancellationToken QueryToken => cancellationToken;

    public override IEnumerable<IReadOnlyList<T>> Chunks
    {
        get
        {
            try { return new ChunksEnumerable(source.Chunks, diagnostics, cancellationToken); }
            catch (Exception error) when (diagnostics.TryMap(error, cancellationToken, out var failure)) { throw failure; }
        }
    }

    private sealed class ChunksEnumerable(IEnumerable<IReadOnlyList<T>> chunks, ProviderDiagnostics diagnostics,
        CancellationToken cancellationToken) : IEnumerable<IReadOnlyList<T>>
    {
        public IEnumerator<IReadOnlyList<T>> GetEnumerator()
        {
            try { return new ChunksEnumerator(chunks.GetEnumerator(), diagnostics, cancellationToken); }
            catch (Exception error) when (diagnostics.TryMap(error, cancellationToken, out var failure)) { throw failure; }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ChunksEnumerator(IEnumerator<IReadOnlyList<T>> chunks, ProviderDiagnostics diagnostics,
        CancellationToken cancellationToken) : IEnumerator<IReadOnlyList<T>>
    {
        public IReadOnlyList<T> Current
        {
            get
            {
                try { return chunks.Current; }
                catch (Exception error) when (diagnostics.TryMap(error, cancellationToken, out var failure)) { throw failure; }
            }
        }

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            try { return chunks.MoveNext(); }
            catch (Exception error) when (diagnostics.TryMap(error, cancellationToken, out var failure)) { throw failure; }
        }

        public void Reset() => chunks.Reset();

        public void Dispose()
        {
            try { chunks.Dispose(); }
            catch (Exception error) when (diagnostics.TryMap(error, cancellationToken, out var failure)) { throw failure; }
        }
    }
}

internal sealed class AsyncProviderRowSource<T>(RowSource<T> source, IAsyncRowSource<T> asyncSource,
    ProviderDiagnostics diagnostics, CancellationToken queryToken)
    : ProviderRowSource<T>(source, diagnostics, queryToken), IAsyncRowSource<T>
{
    public IAsyncEnumerable<IReadOnlyList<T>> ChunksAsync => ReadAsync();

    private async IAsyncEnumerable<IReadOnlyList<T>> ReadAsync(
        [global::System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken readerToken = default)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(QueryToken, readerToken);
        var token = session.Token;
        token.ThrowIfCancellationRequested();
        var reader = Diagnostics.Run(() => asyncSource.ChunksAsync.GetAsyncEnumerator(token), token);
        var failed = false;
        try
        {
            while (true)
            {
                IReadOnlyList<T> chunk;
                try
                {
                    token.ThrowIfCancellationRequested();
                    if (!await reader.MoveNextAsync().ConfigureAwait(false)) break;
                    chunk = reader.Current;
                }
                catch (Exception error)
                {
                    failed = true;
                    if (Diagnostics.TryMap(error, token, out var failure)) throw failure;
                    throw;
                }
                yield return chunk;
            }
        }
        finally
        {
            try { await reader.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) when (failed) { /* Preserve the original read error. */ }
            catch (Exception error) when (Diagnostics.TryMap(error, token, out var failure)) { throw failure; }
        }
    }
}
