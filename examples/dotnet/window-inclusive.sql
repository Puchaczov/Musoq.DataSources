with methods as (
    select distinct f.TraceId, f.StackId, f.MethodIndex, f.ModuleName, f.MethodName
    from dotnet.stackFrames($capture) f
    where f.TraceId = $trace
)
select m.MethodIndex, m.ModuleName, m.MethodName, Count(1) as OverlappingThreadSamples
from dotnet.threadSamples($capture) s
left outer join methods m on s.TraceId = m.TraceId and s.StackId = m.StackId
where s.TraceId = $trace and s.ProcessId = $pid
  and s.TimestampUs >= $startUs and s.TimestampUs < $endUs
group by m.MethodIndex, m.ModuleName, m.MethodName
order by OverlappingThreadSamples desc
