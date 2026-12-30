param(capture: string)
select ProcessId, Gen0Collections, Gen1Collections, Gen2Collections, SuspensionUs,
       SuspensionPercent, PauseCount, P95PauseUs, MaxPauseUs
from dotnet.gcSummary($capture)
order by SuspensionUs desc
