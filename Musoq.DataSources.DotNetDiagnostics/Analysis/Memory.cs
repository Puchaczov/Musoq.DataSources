namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record AllocationSite(
    string TraceId, int ProcessId, string? ModuleName, string? MethodName, string? TypeName,
    long AllocationTicks, long? SampledBytes, double? PercentOfSampledBytes, long? LargeObjectTicks
);

public sealed record AllocationTotal(
    string TraceId, int ProcessId, long AllocationTicks, long? SampledBytes,
    double? SampledBytesPerSecond, long? LargeObjectTicks, long? LargeObjectSampledBytes, long UnknownAmounts
);

public sealed record GcTotal(
    string TraceId, int ProcessId, long? Gen0Collections, long? Gen1Collections, long? Gen2Collections,
    long? PauseCount, long? SuspensionUs, long? P50PauseUs, long? P95PauseUs, long? MaxPauseUs,
    double? SuspensionPercent
);

internal sealed partial class Store
{
    internal IEnumerable<object> AllocationReport(Window w, bool sites)
    {
        bool kinds = HasEvidence("allocationKindsV1");
        string source = kinds ? "allocations a left join allocationKindsV1 k on a.rowid=k.rowid" : "allocations";
        string large = kinds ? "sum(case when Kind='Large' then 1 else 0 end)" : "null";
        string bytes = kinds ? "sum(case when Kind='Large' then AllocationAmountBytes else 0 end)" : "null";
        if (!sites)
            return Query<AllocationTotal>($"""
                with data as (
                    select TraceId, ProcessId, count(*) ticks, sum(AllocationAmountBytes) amount,
                           {large} big, {bytes} bigBytes, count(*)-count(AllocationAmountBytes) missing
                    from {source} where {w.Points} group by TraceId, ProcessId
                )
                select d.TraceId, ProcessId, ticks, amount, amount*1000000.0/nullif({w.Duration},0),
                       big, bigBytes, missing
                from data d left join traces t on d.TraceId=t.TraceId
                """, w.Bind);
        return Query<AllocationSite>($"""
            with sites as (
                select TraceId, ProcessId, StackId, TypeName, count(*) ticks, sum(AllocationAmountBytes) amount,
                       {large} big from {source} where {w.Points}
                group by TraceId, ProcessId, StackId, TypeName
            )
            select s.TraceId, ProcessId, ModuleName, MethodName, TypeName, sum(ticks), sum(amount),
                   sum(amount)*100.0/nullif(sum(sum(amount)) over (partition by s.TraceId,ProcessId),0), sum(big)
            from sites s left join stackFrames f on s.TraceId=f.TraceId and s.StackId=f.StackId and f.Depth=0
            group by s.TraceId, ProcessId, ModuleName, MethodName, TypeName
            """, w.Bind);
    }

    internal IEnumerable<GcTotal> Garbage(Window w) => Query<GcTotal>($"""
        with clipped as (
            select TraceId,ProcessId,{w.Begin} b,{w.Finish} e from gcPauses where {w.Intervals}
        ), ranked as (
            select *, max(e) over (partition by TraceId,ProcessId order by b,e
                                    rows between unbounded preceding and 1 preceding) prior,
                   row_number() over (partition by TraceId,ProcessId order by e-b) rn,
                   count(*) over (partition by TraceId,ProcessId) n
            from clipped
        ), pauses as (
            select TraceId,ProcessId,count(*) total,sum(max(0,e-max(b,coalesce(prior,b)))) elapsed,
                   max(e-b) filter(where rn=(n+1)/2) median,
                   max(e-b) filter(where rn=(95*n+99)/100) p95,max(e-b) longest
            from ranked group by TraceId,ProcessId
        ), collections as (
            select TraceId,ProcessId,sum(Generation=0) gen0,sum(Generation=1) gen1,sum(Generation=2) gen2
            from gcCollections where {w.Points.Replace("TimestampUs", "StartUs")} group by TraceId,ProcessId
        ), processes as (
            select TraceId,ProcessId from pauses union select TraceId,ProcessId from collections
        )
        select p.TraceId,p.ProcessId,gen0,gen1,gen2,total,elapsed,median,p95,longest,
               elapsed*100.0/nullif({w.Duration},0)
        from processes p left join pauses using(TraceId,ProcessId) left join collections using(TraceId,ProcessId)
        left join traces t using(TraceId)
        """, w.Bind);
}
