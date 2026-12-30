namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record ComparisonCheck(
    string Measurement, string BaselineStatus, string CandidateStatus, long? BaselineDurationUs,
    long? CandidateDurationUs, long? BaselineObservations, long? CandidateObservations, string Recommendation
);

public sealed record Difference(
    string Measurement, string? ModuleName, string? MethodName, string? TypeName,
    string? ProviderName, string? OperationName, string Unit, string Change,
    long? BaselineCount, long? CandidateCount, double? BaselineValue, double? CandidateValue, double? Delta,
    double? BaselinePerSecond, double? CandidatePerSecond, double? DeltaPerSecond,
    long? BaselineSamples, long? CandidateSamples, double? BaselinePercent, double? CandidatePercent,
    double? DeltaPercentagePoints, double? BaselineInclusivePercent, double? CandidateInclusivePercent,
    double? DeltaInclusivePercentagePoints
);

internal sealed partial class Store
{
    private readonly record struct Key(
        string Measurement, string? Module = null, string? Method = null, string? Type = null,
        string? Provider = null, string? Operation = null
    );

    private sealed record Observation(
        Key Key, int Pid, string Unit, long Count, double? Value, long? Samples = null,
        double? Percent = null, double? Inclusive = null, bool Ambiguous = false
    );

    private long? Duration(Window w) => w.End - w.Start ??
        Rows<TraceRow>(Relation.Find("traces")).FirstOrDefault()?.DurationUs;

    private IEnumerable<Observation> Observations(string metric, Window w)
    {
        switch (metric)
        {
            case "hotspots":
                foreach (var h in Hotspots(w))
                    yield return new(new(h.Measurement, h.ModuleName, h.MethodName), h.ProcessId, "samples",
                        h.ExclusiveSamples, h.ExclusiveSamples, h.TotalSamples, h.ExclusivePercent, h.InclusivePercent,
                        h.MethodName == null);
                break;
            case "allocations":
                foreach (var a in AllocationReport(w, true).Cast<AllocationSite>())
                    yield return new(new(metric, a.ModuleName, a.MethodName, a.TypeName), a.ProcessId, "sampled bytes",
                        a.AllocationTicks, a.SampledBytes, Percent: a.PercentOfSampledBytes,
                        Ambiguous: a.TypeName == null || a.MethodName == null);
                break;
            case "gcPauses":
                foreach (var g in Garbage(w))
                    if (g.PauseCount is long pauses)
                        yield return new(new(metric), g.ProcessId, "suspension us", pauses, g.SuspensionUs,
                            Percent: g.SuspensionPercent);
                break;
            case "contentions":
                foreach (var group in Blocking(w, metric).GroupBy(c => (c.ProcessId, c.ModuleName, c.MethodName)))
                    yield return new(new(metric, group.Key.ModuleName, group.Key.MethodName), group.Key.ProcessId,
                        "thread us", group.Sum(c => c.Occurrences), group.Sum(c => c.TotalUs),
                        Ambiguous: group.Key.MethodName == null);
                break;
            case "activities":
                foreach (var span in Query<ActivityMean>($"""
                    select ProcessId, ProviderName, OperationName, count(*), avg({w.Finish}-{w.Begin})
                    from activities where {w.Intervals} group by ProcessId, ProviderName, OperationName
                    """, w.Bind))
                    yield return new(new(metric, Provider: span.Provider, Operation: span.Operation), span.Pid,
                        "mean us", span.Count, span.Mean);
                break;
            case "jit":
                foreach (var group in Compilations(w, true).Cast<CompilationTotal>()
                    .GroupBy(j => (j.ProcessId, j.ModuleName, j.MethodName)))
                {
                    bool ambiguous = group.Select(x => (x.RuntimeId, x.ModuleId, x.MethodId)).Distinct().Skip(1).Any();
                    yield return new(new(metric, group.Key.ModuleName, group.Key.MethodName), group.Key.ProcessId,
                        "JIT us", group.Sum(j => j.CompilationCount), group.Sum(j => j.TotalJitUs), Ambiguous: ambiguous);
                }
                break;
        }
    }

    private sealed record FrameLabel(string? Module, string Method);
    private sealed record ActivityMean(int Pid, string Provider, string Operation, long Count, double Mean);

    private static double? Rate(Observation? row, long? duration) =>
        row?.Key.Measurement == "activities" || duration is not > 0 ? null : row?.Value * 1000000 / duration;

    private Dictionary<Key, Observation> Unique(IEnumerable<Observation> items, out bool multiple)
    {
        var result = new Dictionary<Key, Observation>();
        multiple = false;
        int? process = null;
        foreach (var item in items)
        {
            process ??= item.Pid;
            multiple |= process != item.Pid;
            if (!result.TryAdd(item.Key, item))
                result[item.Key] = item with { Ambiguous = true };
        }
        // Local method indexes disambiguate labels within one input only.
        if (result.Keys.Any(k => k.Method != null))
        {
            var collisions = Query<FrameLabel>("""
                select ModuleName,MethodName from methods where MethodName is not null
                group by ModuleName,MethodName having count(distinct MethodIndex)>1
                """).ToHashSet();
            foreach (var key in result.Keys)
                if (key.Method != null && collisions.Contains(new(key.Module, key.Method)))
                    result[key] = result[key] with { Ambiguous = true };
        }
        return result;
    }

    internal IEnumerable<object> Compare(AnalysisArguments args, string metric)
    {
        var left = args.Scope(2);
        var right = args.Scope(5);
        var path = args.Text(1);
        if (!AnalysisArguments.IsTrace(path))
            throw new AnalysisException("Supply an EventPipe trace or index as the candidate.");
        using var candidate = Read(path, Token);
        if (candidate.IsHeap)
            throw new AnalysisException("The candidate must contain trace data.");
        var before = Duration(left);
        var after = candidate.Duration(right);
        if (metric == "quality")
        {
            var checks = candidate.QualityRows().ToDictionary(q => q.Measurement);
            foreach (var baseline in QualityRows())
            {
                var other = checks[baseline.Measurement];
                string advice = baseline.Status != "Available" ? baseline.Recommendation
                    : other.Status != "Available" ? other.Recommendation
                    : before != after ? "Unequal durations. Compare rates or shares for equivalent workloads."
                    : "Confirm matching workloads, sampling settings, runtime and process scopes.";
                yield return new ComparisonCheck(baseline.Measurement, baseline.Status, other.Status,
                    before, after, baseline.Observations, other.Observations, advice);
            }
            yield break;
        }
        var a = Unique(Observations(metric, left), out bool manyBefore);
        var b = candidate.Unique(candidate.Observations(metric, right), out bool manyAfter);
        bool multiple = manyBefore || manyAfter;
        var sourcesA = a.Keys.Select(k => k.Measurement).ToHashSet();
        var sourcesB = b.Keys.Select(k => k.Measurement).ToHashSet();
        foreach (var k in a.Keys.Union(b.Keys))
        {
            Token.ThrowIfCancellationRequested();
            var x = a.GetValueOrDefault(k);
            var y = b.GetValueOrDefault(k);
            var unit = (x ?? y!).Unit;
            bool ambiguous = multiple || x?.Ambiguous == true || y?.Ambiguous == true;
            bool missing = !sourcesA.Contains(k.Measurement) || !sourcesB.Contains(k.Measurement);
            var change = ambiguous ? "Ambiguous" : missing ? "Unavailable"
                : x == null ? "Added" : y == null ? "Removed" : "Matched";
            if (ambiguous)
                x = y = null;
            var rateX = Rate(x, before);
            var rateY = Rate(y, after);
            yield return new Difference(k.Measurement, k.Module, k.Method, k.Type, k.Provider, k.Operation,
                unit, change, x?.Count, y?.Count, x?.Value, y?.Value, y?.Value - x?.Value, rateX, rateY, rateY - rateX,
                x?.Samples, y?.Samples, x?.Percent, y?.Percent, y?.Percent - x?.Percent,
                x?.Inclusive, y?.Inclusive, y?.Inclusive - x?.Inclusive);
        }
    }
}
