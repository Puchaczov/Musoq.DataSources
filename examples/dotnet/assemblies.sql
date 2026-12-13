select a.AssemblyName, a.EventName, Count(1) as Observations
from #dotnet.assemblies('capture.midx') a
group by a.AssemblyName, a.EventName
order by Observations desc
