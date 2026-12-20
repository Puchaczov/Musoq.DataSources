select a.ProviderName, a.OperationName, a.ActivityId, a.ParentActivityId,
       a.StartUs, a.EndUs, a.DurationUs
from dotnet.activities($capture) a
where a.TraceId = $trace and a.ProcessId = $pid
  and (a.ActivityId = $activity or a.ParentActivityId = $activity)
order by a.StartUs
