select a.OperationName, p.Generation,
    OverlapDuration(a.StartUs, a.EndUs, p.StartUs, p.EndUs) as PauseOverlapUs
from #dotnet.activities('capture.midx') a
inner join #dotnet.gcPauses('capture.midx') p
    on a.TraceId = p.TraceId and a.ProcessId = p.ProcessId
    and (a.StartUs, a.EndUs) overlaps (p.StartUs, p.EndUs)
order by PauseOverlapUs desc
take 30
