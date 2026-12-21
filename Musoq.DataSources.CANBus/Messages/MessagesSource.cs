using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.CANBus.Components;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.Messages;

internal class MessagesSource(ICANBusApi canBusApi, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<MessageEntity>(executionContext.EndWorkToken)
{
    protected override async Task CollectChunksAsync(
        IChunkWriter<MessageEntity> writer,
        CancellationToken cancellationToken)
    {
        var messages = await canBusApi.GetMessagesAsync(cancellationToken);
        var acceptedPredicate = executionContext.Plan.AcceptedPredicate;

        var chunk = new List<MessageEntity>();
        foreach (var item in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entity = new MessageEntity(item);
            if (!CANBusSourcePlanner.MatchesMessage(acceptedPredicate, entity)) continue;
            chunk.Add(entity);
            if (chunk.Count < RowChunking.DefaultChunkSize) continue;
            await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            chunk = [];
        }

        if (chunk.Count > 0) await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
    }
}
