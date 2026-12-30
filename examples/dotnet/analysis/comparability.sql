param(baseline: string, capture: string)
select Measurement, BaselineStatus, CandidateStatus, BaselineDurationUs, CandidateDurationUs, Recommendation
from dotnet.comparisonQuality($baseline, $capture)
order by Measurement
