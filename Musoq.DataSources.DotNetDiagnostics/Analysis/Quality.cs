namespace Musoq.DataSources.DotNetDiagnostics.Reader;

public sealed record Quality(
    string Measurement, string Status, long? Observations, double? CoveragePercent,
    long? MissingStacks, long? UnresolvedFrames, int? EventsLost, string Recommendation
);

public sealed record MeasurementInfo(
    string Measurement, string? ProviderName, string? EventName, string? FieldName,
    long? Observations, bool Retained, bool MarkerEventsOnly
);

internal sealed partial class Store
{
    internal IEnumerable<T> Query<T>(string sql, params (string Name, object? Value)[] bindings)
    {
        Token.ThrowIfCancellationRequested();
        using var command = Command(sql);
        foreach (var (name, value) in bindings)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var registration = Token.Register(() => SQLitePCL.raw.sqlite3_interrupt(_db.Handle));
        using var reader = command.ExecuteReader();
        var create = Readers<T>.Cache.GetOrAdd(typeof(T), BuildReader<T>);
        var ordinals = Enumerable.Range(0, reader.FieldCount).ToArray();
        while (reader.Read())
        {
            Token.ThrowIfCancellationRequested();
            yield return create(reader, ordinals);
        }
    }

    internal IEnumerable<MeasurementInfo> Measurements()
    {
        var counts = Counts();
        foreach (var table in Relation.All.Where(r => !r.Heap))
            yield return new(table.Name, null, null, null, counts.TryGetValue(table.Name, out var n) ? n : null,
                Retains(table.Name), Profile && IncludeMarkers && table.Name == "events");
        foreach (var provider in Rows<ProviderRow>(Relation.Find("providers")))
            yield return new("providers", provider.ProviderName, null, null, provider.EventCount, true, false);
        foreach (var field in Coverage ?? [])
            yield return new("eventPayloads", field.Provider, field.Event, field.Field, field.MatchedRows, true, false);
    }

    private sealed record Count(long Value);
    private sealed record StackCoverage(long Missing, long Unresolved);

    internal IEnumerable<Quality> QualityRows()
    {
        var lost = Rows<TraceRow>(Relation.Find("traces")).FirstOrDefault()?.EventsLost;
        var warnings = Rows<DiagnosticRow>(Relation.Find("diagnostics")).Select(r => r.Relation).ToHashSet();
        var counts = Counts();
        foreach (var (name, evidence) in new[] { ("methodVersions", "versionsV1"), ("sourceLocations", "sourceMapV1"),
            ("inliningDecisions", "inlineV1"), ("jitDetails", "jitDetailsV1"), ("allocationKinds", "allocationKindsV1") })
        {
            bool available = HasEvidence(evidence);
            yield return new(name, available ? lost > 0 ? "Incomplete" : "Available" : "Unavailable",
                available ? Query<Count>($"select count(*) from [{evidence}]").Single().Value : null,
                null, null, null, lost, available ? "Check loss before comparison."
                : "Reindex the original with the full preset. If still absent, check the runtime event selection.");
        }
        foreach (var table in new[] { "threadSamples", "cpuSamples", "stackFrames", "allocations", "activities",
            "jit", "gcPauses", "gcCollections", "contentions", "waits", "exceptions", "tasks", "threadPool",
            "providers", "events", "eventPayloads", "counters" })
        {
            Token.ThrowIfCancellationRequested();
            if (!counts.TryGetValue(table, out var n))
            {
                yield return new(table, "NotIndexed", null, null, null, null, lost,
                    "Reindex the original trace with the full preset and select required payload fields.");
                continue;
            }
            long? missing = null, unresolved = null;
            if (table is "threadSamples" or "cpuSamples" or "allocations")
            {
                var stats = Query<StackCoverage>($"""
                    with samples as (
                        select TraceId,StackId,count(*) n from [{table}] group by TraceId,StackId
                    )
                    select coalesce(sum(n) filter(where f.StackId is null),0),
                           coalesce(sum(n) filter(where f.StackId is not null and nullif(f.MethodName,'') is null),0)
                    from samples s left join stackFrames f
                    on s.TraceId=f.TraceId and s.StackId=f.StackId and f.Depth=0
                    """).Single();
                missing = stats.Missing;
                unresolved = stats.Unresolved;
            }
            bool payload = table == "eventPayloads" && n == 0 && Coverage is not { Length: > 0 };
            bool partial = lost > 0 || warnings.Contains(table) || missing > 0 || unresolved > 0
                || (table == "events" && Profile);
            string status = payload ? "NotSelected" : n == 0 ? "NoObservations" : partial ? "Incomplete" : "Available";
            string advice = status switch
            {
                "NotSelected" => "Index with explicit --payload selectors.",
                "NoObservations" when table == "cpuSamples" => "Check for kernel CPU samples. Thread samples include waits.",
                "NoObservations" when table == "threadSamples" => "Check the dotnet-sampled-thread-time profile.",
                "NoObservations" when table == "allocations" => "Check the gc-verbose profile for allocation ticks.",
                "NoObservations" when table == "jit" => "Check runtime JIT and loader events.",
                "NoObservations" when table == "activities" => "Check paired Start and Stop events and activity IDs.",
                "NoObservations" => "Check provider configuration and diagnostics before interpreting an empty result.",
                "Incomplete" when lost > 0 => "Reduce event volume or increase capture buffers and repeat.",
                "Incomplete" => "Inspect stack resolution, marker selection and diagnostics before attribution.",
                _ => "Check the process and observation interval.",
            };
            yield return new(table, status, payload ? null : n,
                n > 0 ? 100.0 * (n - missing - unresolved) / n : null, missing, unresolved, lost, advice);
        }
    }
}
