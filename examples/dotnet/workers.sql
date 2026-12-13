select w.TimestampUs, w.EventName, w.ActiveWorkers, w.NewWorkers
from #dotnet.threadPool('capture.midx') w
order by w.TimestampUs
