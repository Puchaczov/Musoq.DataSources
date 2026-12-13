select DurationUs from #dotnet.activities('capture.midx')
where ProviderName = 'Diagnostics-Workload' and OperationName = 'Operation'
