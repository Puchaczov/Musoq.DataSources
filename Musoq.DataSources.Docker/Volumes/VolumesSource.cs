using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Docker.Volumes;

internal class VolumesSource(IDockerApi api, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<VolumeEntity>(executionContext.EndWorkToken)
{
    private const string VolumesSourceName = "docker_volumes";

    protected override async Task CollectChunksAsync(IChunkWriter<VolumeEntity> writer, CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(executionContext))
        {
            var filtered = PatternSourcePlan.Read(executionContext, inner => new VolumesSource(api, inner), DockerNativePatterns.Volume.Names);
            foreach (var chunk in filtered.Chunks)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            }
            return;
        }

        executionContext.ReportDataSourceBegin(VolumesSourceName);

        long emitted = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var native = NativePatternExecution.Get(executionContext);
            native?.PageRead();
            var volumes = await api.ListVolumesAsync(cancellationToken).ConfigureAwait(false);
            var rows = volumes
                .Where(value => { cancellationToken.ThrowIfCancellationRequested(); return native?.Matches(value, DockerNativePatterns.Volume) != false; })
                .Select(value => { var row = new VolumeEntity(value); native?.Constructed(); return row; })
                .Where(entity => DockerSourcePlanner.Matches(executionContext.Plan.AcceptedPredicate, entity));

            foreach (var chunk in rows.Chunk(RowChunking.DefaultChunkSize))
            {
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
                emitted += chunk.Length;
            }
            executionContext.ReportDataSourceRowsKnown(VolumesSourceName, emitted);
        }
        finally
        {
            executionContext.ReportDataSourceEnd(VolumesSourceName, emitted);
        }
    }
}
