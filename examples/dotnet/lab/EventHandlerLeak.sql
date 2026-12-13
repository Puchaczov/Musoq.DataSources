select 1 as Hit from #dotnet.objects('capture.midx') o
inner join #dotnet.dominators('capture.midx') d
on o.RuntimeId = d.RuntimeId and o.Address = d.Address
where o.TypeName = 'ForgottenSubscriber' and d.RetainedBytes >= o.SizeBytes
