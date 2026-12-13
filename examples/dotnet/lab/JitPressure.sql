select 1 as Hit from #dotnet.jit('capture.midx') j
inner join #dotnet.activities('capture.midx') a
on a.TraceId = j.TraceId and a.ProcessId = j.ProcessId
and (a.StartUs, a.EndUs) overlaps (j.StartUs, j.EndUs)
where a.ProviderName = 'Diagnostics-Workload'
and j.MethodName like '%SyntheticMethods%' and j.DurationUs > 0
