select j.ModuleName, Count(1) as Compilations, Sum(j.DurationUs) as CompilationUs
from #dotnet.jit('capture.midx') j
group by j.ModuleName
order by CompilationUs desc
