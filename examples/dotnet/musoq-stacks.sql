select f.ModuleName, f.MethodName, Count(1) as FrameOccurrences
from #dotnet.threadSamples('capture.midx') s
inner join #dotnet.stackFrames('capture.midx') f
    on s.TraceId = f.TraceId and s.StackId = f.StackId
where f.ModuleName like '%Musoq%' or f.ModuleName like '%CodeAnalysis%'
group by f.ModuleName, f.MethodName
order by FrameOccurrences desc
take 30
