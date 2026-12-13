select Mean from #dotnet.counters('capture.midx')
where CounterName = 'threadpool-queue-length'
order by Mean desc take 1
