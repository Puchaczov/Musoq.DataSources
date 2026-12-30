using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record Compilation(
    string TraceId, int ProcessId, int ThreadId, long ModuleId, string? ModuleName, string MethodName,
    long StartUs, long EndUs, long DurationUs, int? RuntimeId, long? MethodId, long? ReJitId,
    int? MethodToken, int? NativeCodeBytes, string? OptimizationTier
);

public sealed record MethodVersion(
    string TraceId, int ProcessId, int RuntimeId, long ModuleId, long MethodId, long ReJitId, int MethodToken,
    string MethodName, long TimestampUs, string EventName, string? OptimizationTier, int NativeCodeBytes,
    string AddressHex, bool? IsReadyToRun, bool? IsOsr, bool? IsInstrumented, bool? DynamicPgo
);

public sealed record InlineDecision(
    string TraceId, int ProcessId, int RuntimeId, int ThreadId, long TimestampUs,
    string Inliner, string Inlinee, bool Succeeded, string? FailureReason
);

internal sealed partial class ExecutionReader
{
    private static string? Tier(MethodLoadUnloadVerboseTraceData load) =>
        load.OptimizationTier.ToString() is "Unknown" ? null : load.OptimizationTier.ToString();

    private void RecordOptimization(TraceEvent e, long time)
    {
        void Inline(int runtime, string caller, string target, bool success, string? reason) =>
            db.Evidence("inlineV1", new InlineDecision(id, e.ProcessID, runtime, e.ThreadID, time,
                caller, target, success, reason));

        switch (e)
        {
            case MethodLoadUnloadVerboseTraceData m when !e.EventName.Contains("Unload"):
                var tier = Tier(m);
                // Instrumented code can collect profile data. It does not establish that a later JIT used it.
                bool? pgo = e.PayloadIndex("DynamicPgo") >= 0 && e.PayloadByName("DynamicPgo") is bool used
                    ? used : null;
                db.Evidence("versionsV1", new MethodVersion(id, e.ProcessID, m.ClrInstanceID, m.ModuleID,
                    m.MethodID, m.ReJITID, m.MethodToken, m.MethodNamespace + "." + m.MethodName + m.MethodSignature,
                    time, e.EventName, tier, m.MethodSize, m.MethodStartAddress.ToString("X"),
                    tier == null ? null : tier == "ReadyToRun", tier?.EndsWith("OSR", StringComparison.Ordinal),
                    tier?.EndsWith("Instrumented", StringComparison.Ordinal), pgo));
                break;
            case MethodJitInliningSucceededTraceData i:
                Inline(i.ClrInstanceID, i.InlinerNamespace + "." + i.InlinerName + i.InlinerNameSignature,
                    i.InlineeNamespace + "." + i.InlineeName + i.InlineeNameSignature, true, null);
                break;
            case MethodJitInliningFailedTraceData i:
                Inline(i.ClrInstanceID, i.InlinerNamespace + "." + i.InlinerName + i.InlinerNameSignature,
                    i.InlineeNamespace + "." + i.InlineeName + i.InlineeNameSignature, false, i.FailReason);
                break;
            case MethodJitInliningFailedAnsiTraceData i:
                Inline(i.ClrInstanceID, i.InlinerNamespace + "." + i.InlinerName + i.InlinerNameSignature,
                    i.InlineeNamespace + "." + i.InlineeName + i.InlineeNameSignature, false, i.FailReason);
                break;
        }
    }
}
