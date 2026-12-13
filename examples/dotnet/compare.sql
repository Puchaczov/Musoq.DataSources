with baseline as (
    select a.OperationName, Avg(a.DurationUs) as BaselineUs
    from #dotnet.activities('baseline.midx') a
    group by a.OperationName
), candidate as (
    select a.OperationName, Avg(a.DurationUs) as CandidateUs
    from #dotnet.activities('capture.midx') a
    group by a.OperationName
)
select b.OperationName, b.BaselineUs, c.CandidateUs, c.CandidateUs - b.BaselineUs as DeltaUs
from baseline b
inner join candidate c on b.OperationName = c.OperationName
order by DeltaUs desc
