select g.StartUs, g.EndUs, g.Generation,
       OverlapDuration(g.StartUs, g.EndUs, $startUs, $endUs) as PauseOverlapUs
from dotnet.gcPauses($capture) g
where g.TraceId = $trace and g.ProcessId = $pid
  and (g.StartUs, g.EndUs) overlaps ($startUs, $endUs)
order by g.StartUs
