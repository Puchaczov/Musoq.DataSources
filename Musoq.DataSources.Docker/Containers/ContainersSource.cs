using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Docker.Containers;

internal class ContainersSource(IDockerApi api, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<ContainerEntity>(executionContext.EndWorkToken)
{
    private const string ContainersSourceName = "docker_containers";

    protected override async Task CollectChunksAsync(IChunkWriter<ContainerEntity> writer, CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(executionContext))
        {
            var filtered = PatternSourcePlan.Read(executionContext, inner => new ContainersSource(api, inner), DockerNativePatterns.Container.Names);
            foreach (var chunk in filtered.Chunks)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            }
            return;
        }

        executionContext.ReportDataSourceBegin(ContainersSourceName);

        long emitted = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var native = NativePatternExecution.Get(executionContext);
            native?.PageRead();
            var containers = await api.ListContainersAsync(cancellationToken).ConfigureAwait(false);
            var rows = containers
                .Where(value => { cancellationToken.ThrowIfCancellationRequested(); return native?.Matches(value, DockerNativePatterns.Container) != false; })
                .Select(value => { var row = new ContainerEntity(value); native?.Constructed(); return row; })
                .Where(entity => DockerSourcePlanner.Matches(executionContext.Plan.AcceptedPredicate, entity));

            foreach (var chunk in rows.Chunk(RowChunking.DefaultChunkSize))
            {
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
                emitted += chunk.Length;
            }
            executionContext.ReportDataSourceRowsKnown(ContainersSourceName, emitted);
        }
        finally
        {
            executionContext.ReportDataSourceEnd(ContainersSourceName, emitted);
        }
    }
}
