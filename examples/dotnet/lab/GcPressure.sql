select 1 as Hit from #dotnet.activities('capture.midx') a
inner join #dotnet.gcPauses('capture.midx') p
on a.TraceId = p.TraceId and a.ProcessId = p.ProcessId
and (a.StartUs, a.EndUs) overlaps (p.StartUs, p.EndUs)
where a.ProviderName = 'Diagnostics-Workload'
and OverlapDuration(a.StartUs, a.EndUs, p.StartUs, p.EndUs) > 0
