using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed class Concurrency(string id, Store db)
{
    private readonly Dictionary<(int, string, string, string), Stack<Begin>> _pending = [];
    private readonly HashSet<string> _missing = [];

    private sealed record Begin(string Table, long Time, int Thread, string? Parent, int? Stack);

    internal void Read(TraceEvent e, long time, int? stack)
    {
        int pid = e.ProcessID,
            tid = e.ThreadID;
        string provider = e.ProviderName,
            name = e.EventName;
        var activity = TraceReader.GuidText(e.ActivityID);
        int? Number(string field) => e.PayloadByName(field) is int v ? v : null;
        switch (e)
        {
            case ExceptionTraceData error:
                db.Add(
                    "exceptions",
                    new ExceptionRow(id, pid, tid, time, error.ExceptionType, stack, activity)
                );
                return;
        }
        if (
            provider == "Microsoft-Windows-DotNETRuntime"
            && name.StartsWith("ThreadPool", StringComparison.Ordinal)
        )
            db.Add(
                "threadPool",
                new WorkerRow(
                    id,
                    pid,
                    tid,
                    time,
                    name,
                    Number("ActiveWorkerThreadCount"),
                    Number("NewWorkerThreadCount")
                )
            );
        if (provider == "System.Threading.Tasks.TplEventSource" && Number("TaskID") is int task)
            db.Add(
                "tasks",
                new TaskRow(id, pid, tid, time, task, Number("OriginatingTaskID"), name, activity)
            );

        Correlate(provider, name, pid, tid, time, activity, e.RelatedActivityID, stack);
    }

    internal void Correlate(
        string provider,
        string name,
        int pid,
        int tid,
        long time,
        string? activity,
        Guid related = default,
        int? stack = null
    )
    {
        if (
            !name.EndsWith("/Start", StringComparison.Ordinal)
            && !name.EndsWith("/Stop", StringComparison.Ordinal)
        )
            return;
        var operation = name[..name.LastIndexOf('/')];
        string table;
        if (provider == "Microsoft-Windows-DotNETRuntime")
        {
            if (operation == "Contention")
                table = "contentions";
            else if (operation == "WaitHandleWait")
                table = "waits";
            else
                return;
        }
        else
        {
            if (
                activity == null
                || provider == "System.Threading.Tasks.TplEventSource"
                || provider == "Microsoft-Windows-DotNETRuntimeRundown"
            )
                return;
            table = "activities";
        }
        var identity =
            table == "activities"
                ? activity!
                : tid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var key = (pid, provider, operation, identity);
        if (name.EndsWith("/Start", StringComparison.Ordinal))
        {
            if (!_pending.TryGetValue(key, out var items))
                _pending[key] = items = new();
            items.Push(new Begin(table, time, tid, TraceReader.GuidText(related), stack));
            return;
        }
        if (!_pending.TryGetValue(key, out var entries) || !entries.TryPop(out var begin))
        {
            _missing.Add(table);
            return;
        }
        if (entries.Count == 0)
            _pending.Remove(key);
        if (time < begin.Time)
        {
            _missing.Add(table);
            return;
        }
        db.Add(
            table,
            new SpanRow(
                id,
                pid,
                begin.Thread == tid ? tid : null,
                begin.Thread,
                tid,
                provider,
                operation,
                activity,
                begin.Parent,
                begin.Stack,
                begin.Time,
                time,
                time - begin.Time
            )
        );
    }

    internal void Complete()
    {
        foreach (var starts in _pending.Values)
            _missing.Add(starts.Peek().Table);
        foreach (var table in _missing)
            db.Add(
                "diagnostics",
                new DiagnosticRow(table, "Unpaired start or stop records were excluded.")
            );
    }
}
