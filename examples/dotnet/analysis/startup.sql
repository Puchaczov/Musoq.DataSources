param(capture: string)
select ProcessId, MethodName, OptimizationTier, CompilationCount, TotalJitUs, NativeCodeBytes
from dotnet.jitSummary($capture)
order by TotalJitUs desc
take 20
