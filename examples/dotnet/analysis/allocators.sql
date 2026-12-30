param(capture: string)
select ProcessId, ModuleName, MethodName, TypeName, SampledBytes, PercentOfSampledBytes, LargeObjectTicks
from dotnet.allocationHotspots($capture)
order by SampledBytes desc
take 20
