select c.ThreadId, Count(1) as Occurrences, Sum(c.DurationUs) as ContentionUs
from #dotnet.contentions('capture.midx') c
group by c.ThreadId
order by ContentionUs desc
