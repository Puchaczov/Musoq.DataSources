using System.Collections.Generic;
using System.IO;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.FlatFile;

internal class FlatFileSource(string filePath, SourceExecutionContext executionContext)
    : RowSourceBase<FlatFileEntity>
{
    private const string FlatFileSourceName = "flatfile";

    protected override void CollectChunks(IChunkWriter<FlatFileEntity> writer)
    {
        if (PatternSourcePlan.HasPatterns(executionContext))
        {
            var filtered = PatternSourcePlan.Read(executionContext, inner => new FlatFileSource(filePath, inner));
            foreach (var chunk in filtered.Chunks) { writer.CancellationToken.ThrowIfCancellationRequested(); writer.Write(chunk); }
            return;
        }

        var progress = new DataSourceProgressReporter(executionContext, FlatFileSourceName);
        progress.Begin();
        long totalRowsProcessed = 0;

        try
        {
            if (executionContext.EndWorkToken.IsCancellationRequested)
                return;

            if (!File.Exists(filePath))
            {
                executionContext.ReportWarning(ProviderDiagnostics.AsWarning(
                    FlatFileSchema.Reports.Failure(Musoq.Schema.Diagnostics.DataSourceFailureKind.Unavailable).Report,
                    "The existing empty-result fallback was used because the input file was unavailable."));
                return;
            }

            var rowNum = 0;
            var chunk = new List<FlatFileEntity>();
            var plan = executionContext.Plan;
            long skipped = 0;
            long emitted = 0;

            using var file = File.OpenRead(filePath);
            using var reader = new StreamReader(file);

            while (!plan.AcceptedTake.HasValue || emitted < plan.AcceptedTake.Value)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                var line = reader.ReadLine();
                if (line is null) break;

                var entity = new FlatFileEntity
                {
                    Line = line,
                    LineNumber = checked(++rowNum)
                };
                progress.RowRead();

                if (!FlatFileSourcePlanner.Matches(plan.AcceptedPredicate, entity))
                    continue;

                if (plan.AcceptedSkip.HasValue && skipped < plan.AcceptedSkip.Value)
                {
                    skipped++;
                    continue;
                }

                chunk.Add(entity);
                emitted++;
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
