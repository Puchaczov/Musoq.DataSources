select e.ExceptionType, Count(1) as Throws
from #dotnet.exceptions('capture.midx') e
group by e.ExceptionType
order by Throws desc
