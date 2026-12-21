using Musoq.DataSources.AsyncRowsSource;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Docker.Images;

internal class ImagesSource(IDockerApi api, SourceExecutionContext executionContext)
    : AsyncRowsSourceBase<ImageEntity>(executionContext.EndWorkToken)
{
    private const string ImagesSourceName = "docker_images";

    protected override async Task CollectChunksAsync(IChunkWriter<ImageEntity> writer, CancellationToken cancellationToken)
    {
        if (PatternSourcePlan.HasPatterns(executionContext))
        {
            var filtered = PatternSourcePlan.Read(executionContext, inner => new ImagesSource(api, inner), DockerNativePatterns.Image.Names);
            foreach (var chunk in filtered.Chunks)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);
            }
            return;
        }

        executionContext.ReportDataSourceBegin(ImagesSourceName);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var native = NativePatternExecution.Get(executionContext);
            native?.PageRead();
            var images = await api.ListImagesAsync(cancellationToken).ConfigureAwait(false);
            var rows = images
                .Where(value => { cancellationToken.ThrowIfCancellationRequested(); return native?.Matches(value, DockerNativePatterns.Image) != false; })
                .Select(value => { var row = new ImageEntity(value); native?.Constructed(); return row; })
                .Where(entity => DockerSourcePlanner.Matches(executionContext.Plan.AcceptedPredicate, entity))
                .ToList();

            executionContext.ReportDataSourceRowsKnown(ImagesSourceName, rows.Count);
            foreach (var chunk in rows.Chunk(RowChunking.DefaultChunkSize))
                await WriteChunkAsync(writer, chunk).ConfigureAwait(false);

            executionContext.ReportDataSourceEnd(ImagesSourceName, rows.Count);
        }
        catch
        {
            executionContext.ReportDataSourceEnd(ImagesSourceName, 0);
            throw;
        }
    }
}
