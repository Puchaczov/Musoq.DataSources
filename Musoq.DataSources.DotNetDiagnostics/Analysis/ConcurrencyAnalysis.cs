namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record ExecutionWindow(
    string TraceId, int ProcessId, string ProviderName, string OperationName, string? ActivityId,
    string? ParentActivityId, int? StartThreadId, int? EndThreadId, long? StartUs, long? EndUs,
    long? DurationUs, string Status
);

public sealed record BlockingSite(
    string TraceId, int ProcessId, int ThreadId, string? ModuleName, string? MethodName,
    long Occurrences, long TotalUs, long MaxUs
);

public sealed record ThreadActivity(
    string TraceId, int ProcessId, int ThreadId, string Measurement, long Observations, long? TotalUs
);

public sealed record TimeBucket(
    string TraceId, int ProcessId, long StartUs, string Measurement, long Observations, long? SampledBytes
);

internal sealed partial class Store
{
    internal IEnumerable<ExecutionWindow> Windows(Window w) => Query<ExecutionWindow>($"""
        select TraceId,ProcessId,ProviderName,OperationName,ActivityId,ParentActivityId,StartThreadId,
            EndThreadId,{w.Begin},{w.Finish},{w.Finish}-{w.Begin},
            case when StartUs!={w.Begin} or EndUs!={w.Finish} then 'Clipped' else 'Complete' end
        from activities where {w.Intervals}
        """, w.Bind);

    internal IEnumerable<ExecutionWindow> Markers(AnalysisArguments args)
    {
        if (Coverage != null && args.Markers().Any(m => !Coverage.Any(c => c.Matches(m))))
            throw new AnalysisException("Reindex with --payload for the correlation field on both Start and Stop.");
        return Query<ExecutionWindow>("""
            with markers as (
                select e.TraceId,e.ProcessId,e.ThreadId,e.TimestampUs,e.EventIndex,p.FieldValue id,
                    e.EventName=@op||'/Start' opening
                from events e join eventPayloads p on e.TraceId=p.TraceId and e.EventIndex=p.EventIndex
                where e.ProviderName=@provider and p.FieldName=@field and e.EventName in (@op||'/Start',@op||'/Stop')
            ), pairs as (
                select *, lead(opening) over w followingEvent, lag(opening) over w previousEvent,
                    lead(TimestampUs) over w finish, lead(ThreadId) over w lastThread,
                    sum(case when opening then 1 else -1 end) over w balance
                from markers window w as (partition by TraceId,ProcessId,id order by TimestampUs,EventIndex)
            ), checked as (
                select *, max(balance) over w>1 or min(balance) over w<0 or nullif(id,'') is null ambiguous
                from pairs window w as (partition by TraceId,ProcessId,id)
            )
            select TraceId,ProcessId,@provider,@op,id,null,iif(opening,ThreadId,null),
                case when not opening then ThreadId when not ambiguous and followingEvent=0 then lastThread end,
                iif(opening,TimestampUs,null),
                case when not opening then TimestampUs when not ambiguous and followingEvent=0 then finish end,
                case when opening and not ambiguous and followingEvent=0 then finish-TimestampUs end,
                case when ambiguous then 'Ambiguous' when followingEvent=0 then 'Complete' else 'Incomplete' end
            from checked where opening or ambiguous or previousEvent is not 1
            """, ("@provider", args.Text(1)), ("@op", args.Text(2)), ("@field", args.Text(3)));
    }

    internal void RequireFull(string measurement)
    {
        if (Profile)
            throw new AnalysisException($"Reindex the original trace with --preset full for {measurement}.");
    }

    internal IEnumerable<BlockingSite> Blocking(Window w, string table)
    {
        RequireFull(table);
        return Query<BlockingSite>($"""
            with durations as (
                select TraceId,ProcessId,StartThreadId,StackId,{w.Finish}-{w.Begin} elapsed
                from [{table}] where {w.Intervals}
            )
            select d.TraceId, ProcessId, StartThreadId, ModuleName, MethodName, count(*),sum(elapsed),max(elapsed)
            from durations d left join stackFrames f on d.StackId=f.StackId and d.TraceId=f.TraceId and f.Depth=0
            group by d.TraceId,ProcessId,StartThreadId,ModuleName,MethodName
            """, w.Bind);
    }

    internal IEnumerable<ThreadActivity> Threads(Window w)
    {
        foreach (var table in new[] { "threadSamples", "cpuSamples", "allocations", "contentions", "waits",
            "threadPool", "tasks", "exceptions" }.Where(Retains))
        {
            bool span = table is "contentions" or "waits";
            var elapsed = span ? $"sum({w.Finish}-{w.Begin})" : "null";
            var thread = span ? "StartThreadId" : "ThreadId";
            foreach (var row in Query<ThreadActivity>($"""
                select TraceId,ProcessId,{thread},'{table}',count(*),{elapsed} from [{table}]
                where {(span ? w.Intervals : w.Points)} group by TraceId,ProcessId,{thread}
                """, w.Bind))
                yield return row;
        }
    }

    internal IEnumerable<TimeBucket> Timeline(Window w, long width)
    {
        if (width <= 0)
            throw new AnalysisException("Supply a positive bucket size in microseconds.");
        foreach (var table in new[] { "threadSamples", "cpuSamples", "allocations", "threadPool", "exceptions",
            "gcPauses", "jit", "waits", "contentions" }.Where(Retains))
        {
            var time = table is "gcPauses" or "jit" or "waits" or "contentions" ? "StartUs" : "TimestampUs";
            var bytes = table == "allocations" ? "sum(AllocationAmountBytes)" : "null";
            foreach (var row in Query<TimeBucket>($"""
                select TraceId,ProcessId,({time}/@width)*@width,'{table}',count(*),{bytes} from [{table}]
                where {w.Points.Replace("TimestampUs", time)} group by 1,2,3
                """, [.. w.Bind, ("@width", width)]))
                yield return row;
        }
    }
}
