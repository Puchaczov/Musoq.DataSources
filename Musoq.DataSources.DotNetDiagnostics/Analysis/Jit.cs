namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record CompilationTotal(
    string TraceId, int ProcessId, int? RuntimeId, long ModuleId, string? ModuleName, long? MethodId,
    string MethodName, string? OptimizationTier, long CompilationCount, long TotalJitUs,
    long? NativeCodeBytes, long? ReJitCount
);

internal sealed partial class Store
{
    internal IEnumerable<object> Compilations(Window w, bool summary)
    {
        RequireFull("JIT events");
        string source = HasEvidence("jitDetailsV1")
            ? "select * from jitDetailsV1"
            : """
                select *,null RuntimeId,null MethodId,null ReJitId,null MethodToken,
                       null NativeCodeBytes,null OptimizationTier from jit
                """;
        // Assign completed compilations to their start window, preserving full duration.
        string filter = w.Points.Replace("TimestampUs", "StartUs");
        if (!summary)
            return Query<Compilation>($"select * from ({source}) where {filter}", w.Bind);
        return Query<CompilationTotal>($"""
            select TraceId,ProcessId,RuntimeId,ModuleId,ModuleName,MethodId,MethodName,
                   OptimizationTier,count(*),sum(DurationUs),sum(NativeCodeBytes),sum(ReJitId!=0)
            from ({source}) where {filter}
            group by TraceId,ProcessId,RuntimeId,ModuleId,ModuleName,MethodId,MethodName,OptimizationTier
            """, w.Bind);
    }

    internal IEnumerable<T> Optimization<T>(Window w, string table)
    {
        RequireFull("optimization evidence");
        return HasEvidence(table) ? Query<T>($"select * from [{table}] where {w.Points}", w.Bind) : [];
    }
}
