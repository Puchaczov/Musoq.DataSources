select s.ModuleName, s.MethodName, Count(1) as Samples
from #dotnet.threadSamples('capture.midx') s
group by s.ModuleName, s.MethodName
order by Samples desc
take 30
