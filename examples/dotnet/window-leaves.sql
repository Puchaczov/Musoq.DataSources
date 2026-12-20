select f.ModuleName, f.MethodName, Count(1) as OverlappingThreadSamples
from dotnet.threadSamples($capture) s
left outer join dotnet.stackFrames($capture) f
    on s.TraceId = f.TraceId and s.StackId = f.StackId and f.Depth = 0
where s.TraceId = $trace and s.ProcessId = $pid
  and s.TimestampUs >= $startUs and s.TimestampUs < $endUs
group by f.ModuleName, f.MethodName
order by OverlappingThreadSamples desc
