namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record Hotspot(
    string TraceId, int ProcessId, string Measurement, string? ModuleName, string? MethodName,
    long ExclusiveSamples, long InclusiveSamples, long TotalSamples, double ExclusivePercent, double InclusivePercent
);

public sealed record CallerEdge(
    string TraceId, int ProcessId, string Measurement, string? CallerModule, string? Caller,
    string? CalleeModule, string? Callee, long Samples, double PercentOfCallee
);

public sealed record CalleeEdge(
    string TraceId, int ProcessId, string Measurement, string? CallerModule, string? Caller,
    string? CalleeModule, string? Callee, long Samples, double PercentOfCaller
);

public sealed record Folded(
    string TraceId, int ProcessId, string Measurement, string Path, long Samples
);

public sealed record CallNode(
    string TraceId, int ProcessId, string Measurement, long NodeId, long? ParentId, int Depth,
    string? ModuleName, string? MethodName, long InclusiveSamples, long ExclusiveSamples
);

internal readonly record struct Window(int? Process = null, long? Start = null, long? End = null)
{
    internal string Points => Process == null ? "1" : "ProcessId=@pid and TimestampUs>=@lo and TimestampUs<@hi";
    internal string Intervals => Process == null ? "1" : "ProcessId=@pid and StartUs<@hi and EndUs>@lo";
    internal string Duration => Process == null ? "t.DurationUs" : "(@hi-@lo)";
    internal string Begin => Process == null ? "StartUs" : "max(StartUs,@lo)";
    internal string Finish => Process == null ? "EndUs" : "min(EndUs,@hi)";
    internal (string, object?)[] Bind => Process == null ? [] : [("@pid", Process), ("@lo", Start), ("@hi", End)];
}

internal sealed partial class Store
{
    private sealed record StackSample(
        string TraceId, int ProcessId, int? StackId, long Samples, int Depth, string? Module, string? Method
    );

    private readonly record struct Frame(string? Module, string? Method);

    private IEnumerable<(StackSample Key, List<Frame> Frames)> Stacks(string table, Window scope)
    {
        var sql = $"""
            with samples as (
                select TraceId, ProcessId, StackId, count(*) as n from [{table}]
                where {scope.Points} group by TraceId, ProcessId, StackId
            )
            select s.TraceId,s.ProcessId,s.StackId,s.n,coalesce(f.Depth,0),f.ModuleName,nullif(f.MethodName,'')
            from samples s left join stackFrames f on s.TraceId=f.TraceId and s.StackId=f.StackId
            order by s.TraceId,s.ProcessId,s.StackId,f.Depth
            """;
        StackSample? key = null;
        var frames = new List<Frame>();
        foreach (var row in Query<StackSample>(sql, scope.Bind))
        {
            if (key != null && (key.TraceId, key.ProcessId, key.StackId) != (row.TraceId, row.ProcessId, row.StackId))
            {
                yield return (key, frames);
                frames.Clear();
                key = null;
            }
            key ??= row;
            if (row.Depth != frames.Count)
            {
                if (row.Depth < frames.Count)
                    throw new InvalidDataException("Duplicate stack depth.");
                frames.Add(default);
            }
            frames.Add(new(row.Module, row.Method));
        }
        if (key != null)
            yield return (key, frames);
    }

    private sealed class Weight
    {
        internal long Inclusive;
        internal long Exclusive;
    }

    private IEnumerable<string> SampleTables() =>
        Profile ? ["threadSamples"] : ["threadSamples", "cpuSamples"];

    internal IEnumerable<Hotspot> Hotspots(Window scope)
    {
        foreach (var table in SampleTables())
        {
            var methods = new Dictionary<Frame, Weight>();
            var seen = new HashSet<Frame>();
            long total = 0;
            (string Trace, int Pid) group = default;
            IEnumerable<Hotspot> Results() => methods.Select(pair =>
                new Hotspot(group.Trace!, group.Pid, table, pair.Key.Module, pair.Key.Method,
                    pair.Value.Exclusive, pair.Value.Inclusive, total,
                    pair.Value.Exclusive * 100d / total, pair.Value.Inclusive * 100d / total));
            foreach (var (key, frames) in Stacks(table, scope))
            {
                if (group != (key.TraceId, key.ProcessId))
                {
                    foreach (var row in Results())
                        yield return row;
                    methods.Clear();
                    total = 0;
                    group = (key.TraceId, key.ProcessId);
                }
                total += key.Samples;
                seen.Clear();
                foreach (var frame in frames)
                {
                    if (!seen.Add(frame))
                        continue;
                    if (!methods.TryGetValue(frame, out var weight))
                        methods.Add(frame, weight = new());
                    weight.Inclusive += key.Samples;
                    if (seen.Count == 1)
                        weight.Exclusive += key.Samples;
                }
            }
            foreach (var row in Results())
                yield return row;
        }
    }

    internal IEnumerable<object> Edges(Window scope, string method, bool callers)
    {
        foreach (var table in SampleTables())
        {
            var totals = new Dictionary<(string, int, Frame), long>();
            var edges = new Dictionary<(string, int, Frame, Frame), long>();
            var visited = new HashSet<Frame>();
            var seen = new HashSet<(Frame, Frame)>();
            foreach (var (key, frames) in Stacks(table, scope))
            {
                visited.Clear();
                seen.Clear();
                for (int i = 0; i < frames.Count; i++)
                {
                    var target = frames[i];
                    if (target.Method?.Contains(method, StringComparison.Ordinal) != true)
                        continue;
                    var group = (key.TraceId, key.ProcessId, target);
                    if (visited.Add(target))
                        totals[group] = totals.GetValueOrDefault(group) + key.Samples;
                    var other = callers ? i + 1 : i - 1;
                    if (other < 0 || other >= frames.Count || !seen.Add((target, frames[other])))
                        continue;
                    var edge = (key.TraceId, key.ProcessId, target, frames[other]);
                    edges[edge] = edges.GetValueOrDefault(edge) + key.Samples;
                }
            }
            foreach (var ((trace, pid, target, other), count) in edges)
            {
                var percent = 100d * count / totals[(trace, pid, target)];
                yield return callers
                    ? new CallerEdge(trace, pid, table, other.Module, other.Method, target.Module, target.Method, count, percent)
                    : new CalleeEdge(trace, pid, table, target.Module, target.Method, other.Module, other.Method, count, percent);
            }
        }
    }

    private sealed class Node(long id, int depth)
    {
        internal readonly long Id = id;
        internal readonly int Depth = depth;
        internal long Inclusive;
        internal long Exclusive;
    }

    internal IEnumerable<object> Tree(Window scope, bool folded)
    {
        foreach (var table in SampleTables())
        {
            var paths = new Dictionary<(string, int, string), long>();
            var nodes = new Dictionary<(string, int, long?, Frame), Node>();
            foreach (var (key, frames) in Stacks(table, scope))
            {
                frames.Reverse();
                if (folded)
                {
                    var path = string.Join(';', frames.Select(f =>
                        $"{f.Module ?? "?"}!{f.Method ?? "?"}".Replace(';', ':').ReplaceLineEndings(" ")));
                    var k = (key.TraceId, key.ProcessId, path);
                    paths[k] = paths.GetValueOrDefault(k) + key.Samples;
                    continue;
                }
                long? parent = null;
                for (int i = 0; i < frames.Count; i++)
                {
                    var k = (key.TraceId, key.ProcessId, parent, frames[i]);
                    if (!nodes.TryGetValue(k, out var node))
                        nodes.Add(k, node = new(nodes.Count + 1L, i));
                    parent = node.Id;
                    node.Inclusive += key.Samples;
                    if (i == frames.Count - 1)
                        node.Exclusive += key.Samples;
                }
            }
            foreach (var ((trace, pid, path), count) in paths)
                yield return new Folded(trace, pid, table, path, count);
            foreach (var ((trace, pid, parent, frame), node) in nodes)
                yield return new CallNode(trace, pid, table, node.Id, parent, node.Depth, frame.Module,
                    frame.Method, node.Inclusive, node.Exclusive);
        }
    }
}
