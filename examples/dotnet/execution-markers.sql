select e.ProcessId, e.ActivityId, e.TimestampUs, e.EventName, e.EventIndex
from dotnet.eventPayloads($capture, $provider, $eventName, $field) p
inner join dotnet.events($capture) e on e.TraceId = p.TraceId and e.EventIndex = p.EventIndex
where e.TraceId = $trace and e.ProcessId = $pid and p.FieldValue = $execution
order by e.TimestampUs
