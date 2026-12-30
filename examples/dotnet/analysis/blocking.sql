param(capture: string)
select ProcessId, ThreadId, Measurement, Observations, TotalUs
from dotnet.threadSummary($capture)
where Measurement = 'waits' or Measurement = 'contentions'
order by TotalUs desc
take 20
