select AllocationAmountBytes from #dotnet.allocations('capture.midx')
where TypeName like '%Byte%'
