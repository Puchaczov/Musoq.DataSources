param(capture: string, method: string)
select ProcessId, Measurement, Caller, Callee, Samples, PercentOfCallee
from dotnet.callers($capture, $method)
order by Samples desc
take 20
