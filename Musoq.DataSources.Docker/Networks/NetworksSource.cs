using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Docker.Networks;

internal class NetworksSource(IDockerApi api, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<NetworkEntity>(executionContext.EndWorkToken)
{
    private const string NetworksSourceName = "docker_networks";

    protected override async Task CollectChunksAsync(IChunkWriter<NetworkEntity> writer, CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(executionContext))
        {
            var filtered = PatternSourcePlan.Read(executionContext, inner => new NetworksSource(api, inner), DockerNativePatterns.Network.Names);
            foreach (var chunk in filtered.Chunks)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            }
            return;
        }

        executionContext.ReportDataSourceBegin(NetworksSourceName);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var native = NativePatternExecution.Get(executionContext);
            native?.PageRead();
            var networks = await api.ListNetworksAsync(cancellationToken).ConfigureAwait(false);
            var rows = networks
                .Where(value => { cancellationToken.ThrowIfCancellationRequested(); return native?.Matches(value, DockerNativePatterns.Network) != false; })
                .Select(value => { var row = new NetworkEntity(value); native?.Constructed(); return row; })
                .Where(entity => DockerSourcePlanner.Matches(executionContext.Plan.AcceptedPredicate, entity))
                .ToList();

            executionContext.ReportDataSourceRowsKnown(NetworksSourceName, rows.Count);
            foreach (var chunk in rows.Chunk(RowChunking.DefaultChunkSize))
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);

            executionContext.ReportDataSourceEnd(NetworksSourceName, rows.Count);
        }
        catch
        {
            executionContext.ReportDataSourceEnd(NetworksSourceName, 0);
            throw;
        }
    }
}
