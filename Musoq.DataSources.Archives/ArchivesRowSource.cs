using System.Collections.Generic;
using System.IO;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;
using SharpCompress.Readers;

namespace Musoq.DataSources.Archives;

internal class ArchivesRowSource(string path, SourceExecutionContext executionContext) : RowSourceBase<EntryWrapper>
{
    private static readonly PatternColumnBindings<SharpCompress.Common.IEntry> NativeBindings = new(("Key", row => row.Key), ("LinkTarget", row => row.LinkTarget));
    private const string ArchivesSourceName = "archives";

    protected override void CollectChunks(IChunkWriter<EntryWrapper> writer)
    {
        var progress = new DataSourceProgressReporter(executionContext, ArchivesSourceName);
        progress.Begin();
        long totalRowsProcessed = 0;

        try
        {
            writer.CancellationToken.ThrowIfCancellationRequested();
            executionContext.EndWorkToken.ThrowIfCancellationRequested();
            NativePatternExecution.Get(executionContext)?.ContentOpened();
            using var stream = File.OpenRead(path);
            using var reader = ReaderFactory.OpenReader(stream, new ReaderOptions
            {
                LeaveStreamOpen = true
            });

            var index = 0;
            var chunk = new List<EntryWrapper>();
            var acceptedPredicate = executionContext.Plan.AcceptedPredicate;

            while (true)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                if (!reader.MoveToNextEntry()) break;
                progress.RowRead();
                var entryIndex = index++;
                var native = NativePatternExecution.Get(executionContext);
                if (native?.Matches(reader.Entry, NativeBindings) == false) continue;
                var entry = new EntryWrapper(reader.Entry, path, entryIndex);
                native?.Constructed();

                if (!ArchivesSourcePlanner.Matches(acceptedPredicate, entry))
                    continue;

                chunk.Add(entry);
                totalRowsProcessed++;

                if (chunk.Count < RowChunking.DefaultChunkSize)
                    continue;

                writer.Write(chunk);
                chunk = [];
            }

            if (chunk.Count > 0)
                writer.Write(chunk);
        }
        finally
        {
            progress.End(totalRowsProcessed);
        }
    }
}
