select ProviderName, OperationName, StartUs, EndUs, DurationUs, StartThreadId, EndThreadId
from #dotnet.activities('capture.midx')
order by DurationUs desc, StartUs asc
take 30
