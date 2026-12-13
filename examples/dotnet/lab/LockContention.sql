select OverlapDuration(a.StartUs,a.EndUs,c.StartUs,c.EndUs) as BlockedUs
from #dotnet.activities('capture.midx') a
inner join #dotnet.contentions('capture.midx') c
on a.TraceId = c.TraceId and a.ProcessId = c.ProcessId
and (a.StartUs,a.EndUs) overlaps (c.StartUs,c.EndUs)
where a.ProviderName = 'Diagnostics-Workload'
