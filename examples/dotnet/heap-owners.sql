select o.TypeName, o.Address, o.SizeBytes, d.RetainedBytes, d.DominatedObjectCount
from #dotnet.objects('heap.midx') o
inner join #dotnet.dominators('heap.midx') d
    on o.RuntimeId = d.RuntimeId and o.Address = d.Address
order by d.RetainedBytes desc
take 30
