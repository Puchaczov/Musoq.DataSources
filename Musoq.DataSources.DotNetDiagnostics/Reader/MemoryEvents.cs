using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed class MemoryEvents(string id, Store db)
{
    private sealed class Suspension(long start, string reason)
    {
        internal readonly long Start = start;
        internal readonly string Reason = reason;
        internal int? Collection;
        internal int? Generation;
    }

    private readonly Dictionary<(int Pid, int Runtime), Suspension> _suspended = [];

    internal void Read(TraceEvent e, long time)
    {
        var pid = e.ProcessID;
        switch (e)
        {
            case GCSuspendEETraceData s:
                Suspend(pid, s.ClrInstanceID, time, s.Reason);
                break;
            case GCStartTraceData gc:
                Start(
                    pid,
                    gc.ClrInstanceID,
                    time,
                    gc.Count,
                    gc.Depth,
                    gc.Reason.ToString(),
                    gc.Type.ToString()
                );
                break;
            case GCEndTraceData end:
                Stop(pid, end.ClrInstanceID, time, end.Count);
                break;
            case GCNoUserDataTraceData restart when e.EventName == "GC/RestartEEStop":
                Restart(pid, restart.ClrInstanceID, time);
                break;
            case GCHeapStatsTraceData h:
                db.Add(
                    "gcHeapStats",
                    new HeapStatsRow(
                        id,
                        pid,
                        time,
                        h.TotalHeapSize,
                        h.TotalPromoted,
                        h.GenerationSize0,
                        h.GenerationSize1,
                        h.GenerationSize2,
                        h.GenerationSize3,
                        e.PayloadIndex("GenerationSize4") >= 0 ? h.GenerationSize4 : null
                    )
                );
                break;
            case FinalizeObjectTraceData f:
                db.Add(
                    "finalizers",
                    new FinalizerRow(
                        id,
                        pid,
                        e.ThreadID,
                        time,
                        f.TypeName,
                        unchecked((long)f.ObjectID)
                    )
                );
                break;
            default:
                if (
                    e.EventName == "EventCounters"
                    && e.PayloadNames.Length > 0
                    && e.PayloadValue(0) is IDictionary<string, object> envelope
                    && envelope.TryGetValue("Payload", out var inner)
                    && inner is IDictionary<string, object> payload
                    && payload.TryGetValue("Name", out var name)
                )
                {
                    Counter(pid, time, e.ProviderName, name.ToString()!, payload);
                }
                break;
        }
    }

    private readonly Dictionary<
        (int Pid, int Runtime, int Count),
        (long Start, int Gen, string Reason, string Kind)
    > _collections = [];
    private bool _incomplete;

    internal void Suspend(int pid, int runtime, long time, GCSuspendEEReason reason)
    {
        if (reason is not (GCSuspendEEReason.SuspendForGC or GCSuspendEEReason.SuspendForGCPrep))
            return;
        if (!_suspended.TryAdd((pid, runtime), new Suspension(time, reason.ToString())))
        {
            _suspended.Remove((pid, runtime));
            Warn();
        }
    }

    internal void Start(
        int pid,
        int runtime,
        long time,
        int count,
        int generation,
        string reason,
        string kind
    )
    {
        if (!_collections.TryAdd((pid, runtime, count), (time, generation, reason, kind)))
        {
            _collections.Remove((pid, runtime, count));
            _incomplete = true;
            return;
        }
        // A suspension can precede its collection count.
        if (_suspended.TryGetValue((pid, runtime), out var suspension))
        {
            suspension.Collection = count;
            suspension.Generation = generation;
        }
    }

    internal void Stop(int pid, int runtime, long time, int count)
    {
        if (!_collections.Remove((pid, runtime, count), out var gc) || time < gc.Start)
        {
            _incomplete = true;
            return;
        }
        db.Add(
            "gcCollections",
            new CollectionRow(
                id,
                pid,
                runtime,
                count,
                gc.Gen,
                gc.Reason,
                gc.Kind,
                gc.Start,
                time,
                time - gc.Start
            )
        );
    }

    internal void Restart(int pid, int runtime, long time)
    {
        if (!_suspended.Remove((pid, runtime), out var pause))
            return;
        if (time < pause.Start)
        {
            Warn();
            return;
        }
        db.Add(
            "gcPauses",
            new PauseRow(
                id,
                pid,
                runtime,
                pause.Collection,
                pause.Generation,
                pause.Reason,
                pause.Start,
                time,
                time - pause.Start
            )
        );
    }

    internal void Counter(
        int pid,
        long time,
        string provider,
        string name,
        IDictionary<string, object> payload
    )
    {
        double? Number(string key) =>
            payload.TryGetValue(key, out var v) && v is double or float or int or long
                ? Convert.ToDouble(v)
                : null;
        db.Add(
            "counters",
            new CounterRow(
                id,
                pid,
                time,
                provider,
                name,
                Number("Mean"),
                Number("Increment"),
                Number("IntervalSec"),
                payload.TryGetValue("DisplayUnits", out var units) ? units?.ToString() : null
            )
        );
    }

    internal static long Amount(long wide, long narrow) => wide > 0 ? wide : narrow;

    internal void Complete()
    {
        if (_incomplete || _collections.Count > 0)
            db.Add(
                "diagnostics",
                new DiagnosticRow(
                    "gcCollections",
                    "Incomplete or invalid GC intervals were excluded."
                )
            );
        if (_suspended.Count != 0)
            Warn();
    }

    private void Warn() =>
        db.Add("diagnostics", new DiagnosticRow("gcPauses", "Incomplete suspension excluded."));
}
