select RuntimeId, TypeName, ObjectCount, TotalBytes
from #dotnet.types('heap.midx')
order by TotalBytes desc, ObjectCount desc
take 30
