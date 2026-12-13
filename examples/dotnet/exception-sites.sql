select e.ExceptionType, f.ModuleName, f.MethodName, Count(1) as Throws
from #dotnet.exceptions('capture.midx') e
inner join #dotnet.stackFrames('capture.midx') f
    on e.TraceId = f.TraceId and e.StackId = f.StackId
where f.Depth = 0
group by e.ExceptionType, f.ModuleName, f.MethodName
order by Throws desc
take 30
