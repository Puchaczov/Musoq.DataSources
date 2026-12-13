select 1 as Hit from #dotnet.exceptions('capture.midx')
where ExceptionType like '%InvalidOperationException%'
