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
        var excluded = SystemSourcePlanner.Restrict(plan.AcceptedPredicate, ref first, ref end);
        long emitted = 0;

        try
        {
            if (skip > 0 && first < end && plan.AcceptedTake != 0)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                first = Seek(first, end, skip, excluded);
            }

            for (var i = first; i < end && (!plan.AcceptedTake.HasValue || emitted < plan.AcceptedTake.Value); ++i)
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                if (excluded?.Contains(i) == true)
                    continue;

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

    internal static long Seek(long first, long end, long skip, HashSet<long> excluded)
    {
        var target = (Int128)first + skip;
        if (target >= end) return end;
        if (excluded is null) return (long)target;

        // For a small page offset, at most twice the key count is cheaper than sorting a large set.
        if (excluded.Count > 64 && skip <= excluded.Count)
        {
            while (first < end)
            {
                if (!excluded.Contains(first))
                {
                    if (skip == 0) break;
                    skip--;
                }
                first++;
            }
            return first;
        }

        // A correction can cross the next exclusion. Visit each distinct key in order.
        Span<long> keys = excluded.Count <= 64 ? stackalloc long[excluded.Count] : new long[excluded.Count];
        var count = 0;
        foreach (var value in excluded)
            if (value >= first && value < end) keys[count++] = value;
        keys = keys[..count];
        if (count > 1) keys.Sort();
        foreach (var key in keys)
        {
            if (key > target) break;
            if (++target >= end) return end;
        }
        return (long)target;
    }
}
