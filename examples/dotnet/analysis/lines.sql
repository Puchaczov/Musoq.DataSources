param(capture: string, assembly: string, symbols: string)
select FileName, LineNumber, Status, MethodName, ExclusiveSamples, ExclusivePercent
from dotnet.sourceHotspots($capture, $assembly, $symbols)
order by ExclusivePercent desc
take 20
