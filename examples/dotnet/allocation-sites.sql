select a.TypeName, f.ModuleName, f.MethodName, Sum(a.AllocationAmountBytes) as SampledBytes
from #dotnet.allocations('capture.midx') a
inner join #dotnet.stackFrames('capture.midx') f
    on a.TraceId = f.TraceId and a.StackId = f.StackId
where f.Depth = 0
group by a.TypeName, f.ModuleName, f.MethodName
order by SampledBytes desc
take 30
