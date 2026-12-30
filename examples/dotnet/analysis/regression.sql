param(baseline: string, capture: string)
select Measurement, MethodName, Change, BaselineSamples, CandidateSamples,
       BaselinePercent, CandidatePercent, DeltaPercentagePoints
from dotnet.compareHotspots($baseline, $capture)
order by DeltaPercentagePoints desc
take 30
