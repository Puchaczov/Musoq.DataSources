select a.OperationName, t.TypeName, Sum(t.AllocationAmountBytes) as SampledBytes
from #dotnet.activities('capture.midx') a
inner join #dotnet.allocations('capture.midx') t
    on a.TraceId = t.TraceId and a.ProcessId = t.ProcessId
    and t.TimestampUs >= a.StartUs and t.TimestampUs < a.EndUs
group by a.OperationName, t.TypeName
order by SampledBytes desc
take 30
