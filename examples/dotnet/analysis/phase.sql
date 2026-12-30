param(capture: string, pid: int, startUs: long, endUs: long)
select Measurement, ModuleName, MethodName, ExclusivePercent, InclusivePercent, TotalSamples
from dotnet.hotspots($capture, $pid, $startUs, $endUs)
order by ExclusivePercent desc
take 20
