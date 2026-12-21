using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.AsyncRowsSource;

/// <summary>
///     Read rows asynchronously and emit runtime-v2 typed chunks.
/// </summary>
/// <param name="queryCancelledToken">Token that signals the end of the work.</param>
/// <typeparam name="T">Type of the entity.</typeparam>
public abstract class AsyncRowsSourceBase<T>(CancellationToken queryCancelledToken) : RowSourceBase<T>, IAsyncRowSource<T>
{
    /// <inheritdoc />
    public IAsyncEnumerable<IReadOnlyList<T>> ChunksAsync => ReadAsync();

    /// <summary>Await bounded capacity on async reads and preserve synchronous delivery otherwise.</summary>
    protected static ValueTask WriteChunkAsync(IChunkWriter<T> writer, IReadOnlyList<T> rows)
    {
        if (writer is AsyncWriter asyncWriter) return asyncWriter.WriteAsync(rows);
        writer.Write(rows);
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<IReadOnlyList<T>> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(queryCancelledToken, cancellationToken);
        var token = session.Token;
        token.ThrowIfCancellationRequested();
        var channel = Channel.CreateBounded<IReadOnlyList<T>>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true
        });
        var producer = ProduceAsync();
        try
        {
            await foreach (var chunk in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                yield return chunk;
            }
        }
        finally
        {
            await session.CancelAsync().ConfigureAwait(false);
            await producer.ConfigureAwait(false);
        }

        async Task ProduceAsync()
        {
            // Existing collectors may synchronously fill the channel before their first await.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            try
            {
                token.ThrowIfCancellationRequested();
                await CollectChunksAsync(new AsyncWriter(channel.Writer, token), token).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception error)
            {
                channel.Writer.TryComplete(error);
            }
        }
    }

    private sealed class AsyncWriter(ChannelWriter<IReadOnlyList<T>> writer, CancellationToken token)
        : IChunkWriter<T>
    {
        public CancellationToken CancellationToken => token;
        public ValueTask WriteAsync(IReadOnlyList<T> rows) => writer.WriteAsync(rows, token);
        public void Write(IReadOnlyList<T> rows)
        {
            if (!writer.TryWrite(rows)) WriteAsync(rows).AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>
    ///     Collect chunks of typed rows.
    /// </summary>
    /// <param name="writer">Writer used to emit chunks.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task.</returns>
    protected abstract Task CollectChunksAsync(IChunkWriter<T> writer, CancellationToken cancellationToken);

    /// <inheritdoc />
    protected sealed override void CollectChunks(IChunkWriter<T> writer)
    {
        using var linkedTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(queryCancelledToken, writer.CancellationToken);

        try
        {
            CollectChunksAsync(writer, linkedTokenSource.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (linkedTokenSource.IsCancellationRequested)
        {
        }
    }
}
