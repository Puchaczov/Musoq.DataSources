param(baseline: string, capture: string)
select ProviderName, OperationName, Change, BaselineCount, CandidateCount, BaselineValue, CandidateValue, Delta
from dotnet.compareActivities($baseline, $capture)
order by Delta desc
take 20
