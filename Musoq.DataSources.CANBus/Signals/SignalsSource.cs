using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.CANBus.Components;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.CANBus.Signals;

internal class SignalsSource(ICANBusApi canBusApi, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<SignalEntity>(executionContext.EndWorkToken)
{
    protected override async Task CollectChunksAsync(
        IChunkWriter<SignalEntity> writer,
        CancellationToken cancellationToken)
    {
        var signals = await canBusApi.GetMessagesSignalsAsync(cancellationToken);
        var orderMap = new Dictionary<string, int>();
        var acceptedPredicate = executionContext.Plan.AcceptedPredicate;

        var chunk = new List<SignalEntity>();
        foreach (var item in signals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var order = orderMap.GetValueOrDefault(item.Message.Name);
            orderMap[item.Message.Name] = order + 1;
            var entity = new SignalEntity(item.Signal, item.Message, order);
            if (!CANBusSourcePlanner.MatchesSignal(acceptedPredicate, entity)) continue;
            chunk.Add(entity);
            if (chunk.Count < RowChunking.DefaultChunkSize) continue;
            await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            chunk = [];
        }

        if (chunk.Count > 0) await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
    }
}
