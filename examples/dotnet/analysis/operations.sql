param(capture: string)
select ProcessId, ProviderName, OperationName, StartUs, EndUs, DurationUs, Status
from dotnet.executionWindows($capture)
order by DurationUs desc
take 20
