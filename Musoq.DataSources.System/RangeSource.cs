using System;
using System.Collections.Generic;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System;

internal class RangeSource(long min, long max, SourceExecutionContext executionContext) : RowSourceBase<RangeItemEntity>
{
    private const string RangeSourceName = "range";

    protected override void CollectChunks(IChunkWriter<RangeItemEntity> writer)
    {
        executionContext.ReportDataSourceBegin(RangeSourceName);
        var totalRows = Int128.Max(0, (Int128)max - min);
        var plan = executionContext.Plan;
        if (totalRows <= long.MaxValue && plan.AcceptedPredicate is null && !plan.AcceptedSkip.HasValue && !plan.AcceptedTake.HasValue)
            executionContext.ReportDataSourceRowsKnown(RangeSourceName, (long)totalRows);
        var chunk = new List<RangeItemEntity>();
        var skip = plan.AcceptedSkip.GetValueOrDefault();
        var first = min;
        var end = max;
        HashSet<long> excluded = null;
        SystemSourcePlanner.Restrict(plan.AcceptedPredicate, ref first, ref end, ref excluded);
        if (excluded is null && skip > 0)
        {
            first = (long)Int128.Min(end, (Int128)first + skip);
            skip = 0;
        }
        long emitted = 0;

        try
        {
            for (var i = first; i < end && (!plan.AcceptedTake.HasValue || emitted < plan.AcceptedTake.Value); ++i)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                if (excluded?.Contains(i) == true)
                    continue;

                if (skip > 0)
                {
                    skip--;
                    continue;
                }

                chunk.Add(new RangeItemEntity { Value = i });
                emitted++;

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
            executionContext.ReportDataSourceEnd(RangeSourceName, emitted);
        }
    }
}
