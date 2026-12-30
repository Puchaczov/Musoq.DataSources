using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed record AllocationKindEvidence(string Kind);

internal static class TraceReader
{
    internal static string? GuidText(Guid value) => value == Guid.Empty ? null : value.ToString();

    internal static long Us(double ms) => checked((long)Math.Round(ms * 1000));

    internal static void Decode(string path, Store store, Selection[] selections)
    {
        var id = store.Fingerprint;
        var temp = Directory.CreateTempSubdirectory("musoq-events-");
        try
        {
            var etlx = TraceLog.CreateFromEventPipeDataFile(
                path,
                Path.Combine(temp.FullName, "capture.etlx"),
                new TraceLogOptions { KeepAllEvents = true, LocalSymbolsOnly = true }
            );
            using var log = new TraceLog(etlx);
            store.Add(
                "traces",
                new TraceRow(
                    id,
                    log.SessionStartTime.ToUniversalTime(),
                    Us(log.SessionDuration.TotalMilliseconds),
                    log.EventsLost,
                    log.HasCallStacks
                )
            );
            if (store.Wants("processes"))
                foreach (var p in log.Processes)
                    store.Add("processes", new ProcessRow(id, p.ProcessID, p.Name));
            if (store.Wants("threads"))
                foreach (var t in log.Threads)
                    store.Add("threads", new ThreadRow(id, t.Process.ProcessID, t.ThreadID));
            if (log.EventsLost != 0)
                store.Add(
                    "diagnostics",
                    new DiagnosticRow(
                        "events",
                        "Capture lost events. Totals and intervals may be incomplete."
                    )
                );
            var selected = selections.ToLookup(s => (s.Provider, s.Event));
            var counts = selections.ToDictionary(s => s, _ => 0L);
            var indexedWait = false;
            var target = store.Target;
            if (target is "processes" or "threads" or "traces")
                return;
            bool stacks = target is null or "stacks" or "stackFrames" or "methods";
            bool execute = stacks || target is "cpuSamples" or "jit" or "assemblies";
            bool memoryEvents =
                target
                is null
                    or "gcCollections"
                    or "gcPauses"
                    or "gcHeapStats"
                    or "finalizers"
                    or "counters";
            bool concurrent =
                target
                is null
                    or "exceptions"
                    or "tasks"
                    or "activities"
                    or "contentions"
                    or "waits"
                    or "threadPool";
            bool events = target is null or "events" or "providers" or "eventTypes";
            bool needStack =
                stacks
                || concurrent
                || target is "events" or "cpuSamples" or "threadSamples" or "allocations";
            var concurrency = new Concurrency(id, store);
            var memory = new MemoryEvents(id, store);
            var execution = new ExecutionReader(id, store);

            if (target != "modules")
                foreach (var e in log.Events)
                {
                    store.Token.ThrowIfCancellationRequested();
                    var time = Us(e.TimeStampRelativeMSec);
                    var pid = e.ProcessID;
                    var tid = e.ThreadID;
                    var stack = needStack ? e.CallStack() : null;
                    int? sid = stack == null ? null : (int)stack.CallStackIndex;
                    if (execute && !store.Profile)
                        execution.Read(e, stack, time, stacks);
                    if (memoryEvents)
                        memory.Read(e, time);
                    if (concurrent)
                        concurrency.Read(e, time, sid);
                    long index = (long)e.EventIndex;
                    var provider = e.ProviderName;
                    var name = e.EventName;
                    var marker = store.Profile && store.IncludeMarkers && selected.Contains((provider, name));
                    if (events && (!store.Profile || marker))
                        store.Add(
                            "events",
                            new EventRow(
                                id,
                                index,
                                pid,
                                tid,
                                time,
                                e.TimeStamp.Ticks,
                                provider,
                                name,
                                (int)e.ID,
                                GuidText(e.ActivityID),
                                GuidText(e.RelatedActivityID),
                                sid
                            )
                        );
                    if (selections.Length != 0)
                    {
                        if (provider == "System.Threading.Tasks.TplEventSource"
                            && (int)e.ID == 10 && name == "TaskWait/Send")
                            indexedWait = true;
                        foreach (var selection in selected[(provider, name)])
                        {
                            var field = Array.IndexOf(e.PayloadNames, selection.Field);
                            if (field < 0)
                                continue;
                            store.Add("eventPayloads", new PayloadRow(
                                id, index, provider, name, selection.Field, e.PayloadString(field)));
                            counts[selection]++;
                        }
                    }
                    if (target is null or "allocations" or "threadSamples")
                        switch (e)
                        {
                            case GCAllocationTickTraceData allocation:
                                if (!store.Profile && target == null)
                                    store.Evidence("allocationKindsV1", new AllocationKindEvidence(allocation.AllocationKind.ToString()));
                                store.Add(
                                    "allocations",
                                    new AllocationRow(
                                        id,
                                        pid,
                                        tid,
                                        time,
                                        allocation.TypeName,
                                        MemoryEvents.Amount(
                                            allocation.AllocationAmount64,
                                            allocation.AllocationAmount
                                        ),
                                        sid
                                    )
                                );
                                break;
                            default:
                                if (
                                    e.ProviderName == "Microsoft-DotNETCore-SampleProfiler"
                                    && e.EventName == "Thread/Sample"
                                )
                                    execution.Sample(
                                        false,
                                        new SampleRow(
                                            id,
                                            pid,
                                            tid,
                                            time,
                                            sid,
                                            stack?.CodeAddress.ModuleName,
                                            stack?.CodeAddress.FullMethodName
                                        )
                                    );
                                break;
                        }
                }
            if (store.Profile)
            {
                // Expand only stacks actually referenced by retained observations.
                foreach (var table in new[] { "threadSamples", "allocations", "activities" })
                {
                    foreach (var key in store.StackIds(table))
                    {
                        store.Token.ThrowIfCancellationRequested();
                        execution.Expand(log.CallStacks[(CallStackIndex)key]);
                    }
                }
            }
            if (execute || target == "modules")
                execution.Complete(log);
            if (memoryEvents)
                memory.Complete();
            if (concurrent)
                concurrency.Complete();
            if (store.Wants("providers"))
                store.Execute(
                    "insert into providers select TraceId,ProviderName,count(*) from events group by TraceId,ProviderName"
                );
            if (store.Wants("eventTypes"))
                store.Execute(
                    "insert into eventTypes select TraceId,ProviderName,EventName,EventId,count(*) from events group by TraceId,ProviderName,EventName,EventId"
                );
            foreach (
                var (table, source) in new (string, string)[]
                {
                    ("threadSamples", "the dotnet-sampled-thread-time profile"),
                    ("allocations", "the gc-verbose profile"),
                    ("gcCollections", "runtime GC events"),
                    ("gcPauses", "runtime GC suspension events"),
                    ("jit", "runtime JIT and loader events"),
                    ("activities", "application Start/Stop events with activity IDs"),
                    ("counters", "EventCounters with EventCounterIntervalSec"),
                    ("tasks", "System.Threading.Tasks.TplEventSource"),
                    ("contentions", "runtime contention events"),
                    ("waits", "runtime WaitHandleWait events"),
                    ("exceptions", "runtime exception events"),
                }
            )
                if (store.Wants(table))
                    store.Execute(
                        $"insert into diagnostics select '{table}','No matching observations. Check {source}.' where not exists(select 1 from [{table}])"
                    );
            store.Coverage = selections.Select(s => new PayloadCoverage(
                s.Provider, s.Event, s.Field, counts[s],
                indexedWait && s.Provider == "System.Threading.Tasks.TplEventSource"
                    && s.Event == "TaskWaitBegin/Transfer" ? "TaskWait/Send" : null
            )).ToArray();
            if (store.Coverage.Any(c => c.MatchedRows == 0))
                store.Add("diagnostics", new DiagnosticRow("eventPayloads",
                    "No matching field for one or more selectors. Check provider, event and field case."));
        }
        finally
        {
            temp.Delete(true);
        }
    }
}
