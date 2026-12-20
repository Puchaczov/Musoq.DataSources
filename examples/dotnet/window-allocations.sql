select a.TypeName, f.ModuleName, f.MethodName, Count(1) as OverlappingTicks,
       Sum(a.AllocationAmountBytes) as EstimatedBytes
from dotnet.allocations($capture) a
left outer join dotnet.stackFrames($capture) f
    on a.TraceId = f.TraceId and a.StackId = f.StackId and f.Depth = 0
where a.TraceId = $trace and a.ProcessId = $pid
  and a.TimestampUs >= $startUs and a.TimestampUs < $endUs
group by a.TypeName, f.ModuleName, f.MethodName
order by EstimatedBytes desc
