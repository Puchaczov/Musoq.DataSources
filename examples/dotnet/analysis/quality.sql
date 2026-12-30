param(capture: string)
select Measurement, Status, Observations, CoveragePercent, MissingStacks, EventsLost, Recommendation
from dotnet.captureQuality($capture)
order by Measurement
