using System;
using System.Collections.Generic;
using Musoq.DataSources.Common;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Time;

internal class TimeSource(
    DateTimeOffset startAt,
    DateTimeOffset stopAt,
    string resolution,
    SourceExecutionContext executionContext)
    : RowSourceBase<TimeEntity>
{
    private const string TimeSourceName = "time";
    private readonly string _resolution = resolution.ToLowerInvariant();
    private readonly DateTimeOffset _stopAt = InclusiveStop(stopAt, resolution.ToLowerInvariant());

    internal static DateTimeOffset InclusiveStop(DateTimeOffset stopAt, string resolution)
    {
        try
        {
            return resolution switch
            {
                "seconds" => stopAt.AddMilliseconds(1),
                "minutes" => stopAt.AddSeconds(1),
                "hours" => stopAt.AddMinutes(1),
                "days" => stopAt.AddHours(1),
                "months" => stopAt.AddDays(1),
                "years" => stopAt.AddMonths(1),
                _ => throw TimeDiagnostics.InvalidArgument("interval", 2)
            };
        }
        catch (ArgumentOutOfRangeException)
        {
            // The interval tolerance may extend beyond the last representable instant.
            return DateTimeOffset.MaxValue;
        }
    }

    protected override void CollectChunks(IChunkWriter<TimeEntity> writer)
    {
        var progress = new DataSourceProgressReporter(executionContext, TimeSourceName);
        progress.Begin();
        long totalRowsProcessed = 0;

        try
        {
            if (executionContext.EndWorkToken.IsCancellationRequested)
                return;

            var modify = _resolution switch
            {
                "seconds" => (Func<DateTimeOffset, DateTimeOffset>)(offset => offset.AddSeconds(1)),
                "minutes" => offset => offset.AddMinutes(1),
                "hours" => offset => offset.AddHours(1),
                "days" => offset => offset.AddDays(1),
                "months" => offset => offset.AddMonths(1),
                "years" => offset => offset.AddYears(1),
                _ => throw new NotSupportedException($"Chosen resolution '{_resolution}' is not supported.")
            };

            var chunk = new List<TimeEntity>();
            var plan = executionContext.Plan;
            var seek = TimeSourcePlanner.TryWindow(startAt, _stopAt, _resolution, plan,
                out var first, out var count, out var step);
            long skipped = 0;

            foreach (var currentTime in Timestamps())
            {
                writer.CancellationToken.ThrowIfCancellationRequested();
                executionContext.EndWorkToken.ThrowIfCancellationRequested();
                var entity = new TimeEntity(currentTime);
                progress.RowRead();

                if (!seek && !TimeSourcePlanner.Matches(plan.AcceptedPredicate, entity))
                    continue;

                if (!seek && plan.AcceptedSkip.HasValue && skipped < plan.AcceptedSkip.Value)
                {
                    skipped++;
                    continue;
                }

                chunk.Add(entity);
                totalRowsProcessed++;

                if (chunk.Count < RowChunking.DefaultChunkSize)
                    continue;

                writer.Write(chunk);
                chunk = [];
            }

            if (chunk.Count > 0)
                writer.Write(chunk);

            IEnumerable<DateTimeOffset> Timestamps()
            {
                if (seek)
                {
                    for (long i = 0; i < count; i++) yield return first.AddTicks(i * step);
                    yield break;
                }

                var current = startAt;
                while (current <= _stopAt && (!plan.AcceptedTake.HasValue || totalRowsProcessed < plan.AcceptedTake.Value))
                {
                    yield return current;
                    try { current = modify(current); }
                    catch (ArgumentOutOfRangeException) { yield break; }
                }
            }
        }
        finally
        {
            progress.End(totalRowsProcessed);
        }
    }
}
