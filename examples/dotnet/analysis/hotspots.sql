param(capture: string)
select ProcessId, Measurement, ModuleName, MethodName, ExclusiveSamples, ExclusivePercent,
       InclusiveSamples, InclusivePercent, TotalSamples
from dotnet.hotspots($capture)
order by ExclusivePercent desc
take 20
