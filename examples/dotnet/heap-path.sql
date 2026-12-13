select p.RuntimeId, p.Depth, p.TypeName, p.Address, p.ReferenceName
from #dotnet.retentionPath('heap.midx', 4) p
order by p.RuntimeId, p.Depth
