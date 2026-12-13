select 1 as Hit from #dotnet.threadSamples('capture.midx') s
inner join #dotnet.stackFrames('capture.midx') f
on s.TraceId = f.TraceId and s.StackId = f.StackId
where f.MethodName like '%HotKernel%'
