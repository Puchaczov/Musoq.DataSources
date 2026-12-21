using Musoq.Schema.DataSources;

namespace Musoq.DataSources.AsyncRowsSource.Tests;

[TestClass]
public class AsyncRowsSourceBaseTests
{
    [TestMethod]
    public void WhenCollectingRows_ThenEmitsTypedChunks()
    {
        var source = new TestRowsSource(CancellationToken.None, async (writer, _) =>
        {
            writer.Write([1, 2]);
            await Task.Yield();
            writer.Write([3]);
        });

        var chunks = source.Chunks.ToArray();

        Assert.AreEqual(2, chunks.Length);
        CollectionAssert.AreEqual(new[] { 1, 2 }, chunks[0].ToArray());
        CollectionAssert.AreEqual(new[] { 3 }, chunks[1].ToArray());
    }

    [TestMethod]
    public void WhenQueryTokenIsCancelled_ThenLinkedTokenIsCancelled()
    {
        using var queryCancellation = new CancellationTokenSource();
        var observedCancellation = false;
        var source = new TestRowsSource(queryCancellation.Token, (writer, token) =>
        {
            queryCancellation.Cancel();
            observedCancellation = token.IsCancellationRequested;
            writer.Write([1]);
            return Task.CompletedTask;
        });

        _ = source.Chunks.ToArray();

        Assert.IsTrue(observedCancellation);
    }

    [TestMethod]
    public void WhenCollectionObservesCancellation_ThenCompletesWithoutRows()
    {
        using var queryCancellation = new CancellationTokenSource();
        var source = new TestRowsSource(queryCancellation.Token, (_, token) =>
        {
            queryCancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });

        var chunks = source.Chunks.ToArray();

        Assert.AreEqual(0, chunks.Length);
    }

    [TestMethod]
    public void WhenCollectingThrows_ThenExceptionIsPropagated()
    {
        var expectedException = new InvalidOperationException("test exception");
        var source = new TestRowsSource(CancellationToken.None, (_, _) => throw expectedException);

        var actualException = Assert.ThrowsException<InvalidOperationException>(() => source.Chunks.ToArray());

        Assert.AreSame(expectedException, actualException);
    }

    [TestMethod, Timeout(10000)]
    public async Task AsyncBreak_CancelsBlockedProducerAndReleasesItBeforeReturn()
    {
        var closed = false;
        var source = new TestRowsSource(default, async (writer, token) =>
        {
            try
            {
                for (var i = 0; ; i++) await TestRowsSource.Emit(writer, i);
            }
            finally { closed = token.IsCancellationRequested; }
        });
        await foreach (var chunk in source.ChunksAsync)
        {
            Assert.AreEqual(0, chunk.Single());
            break;
        }
        Assert.IsTrue(closed);
    }

    [TestMethod]
    public async Task AsyncExecution_DeliversRowsThenOriginalFailureOnEachRead()
    {
        var error = new IOException();
        var source = new TestRowsSource(default, (writer, _) =>
        {
            writer.Write([7]);
            throw error;
        });
        for (var pass = 0; pass < 2; pass++)
        {
            await using var reader = source.ChunksAsync.GetAsyncEnumerator();
            Assert.IsTrue(await reader.MoveNextAsync());
            Assert.AreEqual(7, reader.Current.Single());
            var actual = await Assert.ThrowsExceptionAsync<IOException>(() => reader.MoveNextAsync().AsTask());
            Assert.AreSame(error, actual);
        }
    }

    [TestMethod]
    public async Task CancelledReader_DoesNotStartProducer()
    {
        var source = new TestRowsSource(default, (_, _) => throw new AssertFailedException());
        await using var reader = source.ChunksAsync.GetAsyncEnumerator(new CancellationToken(true));
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => reader.MoveNextAsync().AsTask());
    }

    private sealed class TestRowsSource(
        CancellationToken cancellationToken,
        Func<IChunkWriter<int>, CancellationToken, Task> collect)
        : AsyncRowsSourceBase<int>(cancellationToken)
    {
        public static ValueTask Emit(IChunkWriter<int> writer, int value) => WriteChunkAsync(writer, [value]);

        protected override Task CollectChunksAsync(IChunkWriter<int> writer, CancellationToken cancellationToken)
        {
            return collect(writer, cancellationToken);
        }
    }
}
