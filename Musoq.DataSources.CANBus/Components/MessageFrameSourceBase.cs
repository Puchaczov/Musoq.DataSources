using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.Components;

internal abstract class MessageFrameSourceBase(SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<MessageFrameEntity>(executionContext.EndWorkToken)
{
    private SourcePredicateExpression? _remainingPredicate = executionContext.Plan.AcceptedPredicate;

    protected Func<uint, bool>? TakeIdFilter()
    {
        var filter = CANBusSourcePlanner.IdFilter(_remainingPredicate);
        if (filter != null) _remainingPredicate = null;
        return filter;
    }

    protected abstract HashSet<string> AllMessagesSet { get; }

    protected abstract Task InitializeAsync(CancellationToken cancellationToken);

    protected abstract IAsyncEnumerable<SourceCanFrame> GetFramesAsync(CancellationToken cancellationToken);

    protected override async Task CollectChunksAsync(
        IChunkWriter<MessageFrameEntity> writer,
        CancellationToken cancellationToken)
    {
        await InitializeAsync(cancellationToken);

        var names = AllMessagesSet;
        var chunk = new List<MessageFrameEntity>();

        await foreach (var frame in GetFramesAsync(cancellationToken))
        {
            if (!CANBusSourcePlanner.MatchesFrame(_remainingPredicate, frame))
                continue;

            chunk.Add(new MessageFrameEntity(
                frame.Timestamp,
                frame.Frame,
                frame.Message,
                names));

            if (chunk.Count < RowChunking.DefaultChunkSize)
                continue;

            await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            chunk = [];
        }

        if (chunk.Count > 0)
            await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
    }

}
