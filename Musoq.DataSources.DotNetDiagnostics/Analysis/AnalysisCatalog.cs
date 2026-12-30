using Musoq.DataSources.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.DotNetDiagnostics.Reader;

internal sealed class AnalysisException(string guidance) : ArgumentException(guidance);

internal sealed record AnalysisEntry(
    Relation Relation,
    Func<Store, AnalysisArguments, IEnumerable<object>> Read,
    (string Name, Type Type)[][] Signatures
);

internal static class AnalysisCatalog
{
    internal static readonly AnalysisEntry[] Entries =
    [
        new(new("captureQuality", typeof(Quality)), (db, _) => db.QualityRows(), [[("path", typeof(string))]]),
        new(new("measurements", typeof(MeasurementInfo)), (db, _) => db.Measurements(), [[("path", typeof(string))]]),
        new(new("hotspots", typeof(Hotspot)), (db, args) => db.Hotspots(args.Scope()),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("callers", typeof(CallerEdge)), (db, args) => db.Edges(args.Scope(2), args.Text(1), true),
            [[("path", typeof(string)), ("method", typeof(string))],
             [("path", typeof(string)), ("method", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("callees", typeof(CalleeEdge)), (db, args) => db.Edges(args.Scope(2), args.Text(1), false),
            [[("path", typeof(string)), ("method", typeof(string))],
             [("path", typeof(string)), ("method", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("callTree", typeof(CallNode)), (db, args) => db.Tree(args.Scope(), false),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("foldedStacks", typeof(Folded)), (db, args) => db.Tree(args.Scope(), true),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("allocationSummary", typeof(AllocationTotal)), (db, args) => db.AllocationReport(args.Scope(), false),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("allocationHotspots", typeof(AllocationSite)), (db, args) => db.AllocationReport(args.Scope(), true),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("gcSummary", typeof(GcTotal)), (db, args) => db.Garbage(args.Scope()),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("executionWindows", typeof(ExecutionWindow)), (db, args) => db.Windows(args.Scope()),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("markerWindows", typeof(ExecutionWindow)), (db, args) => db.Markers(args),
            [[("path", typeof(string)), ("provider", typeof(string)), ("operation", typeof(string)), ("field", typeof(string))]]),
        new(new("contentionHotspots", typeof(BlockingSite)), (db, args) => db.Blocking(args.Scope(), "contentions"),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("waitSummary", typeof(BlockingSite)), (db, args) => db.Blocking(args.Scope(), "waits"),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("threadSummary", typeof(ThreadActivity)), (db, args) => db.Threads(args.Scope()),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("timeline", typeof(TimeBucket)), (db, args) => db.Timeline(args.Scope(2), args.Number(1)),
            [[("path", typeof(string)), ("bucketUs", typeof(long))],
             [("path", typeof(string)), ("bucketUs", typeof(long)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("jitEvents", typeof(Compilation)), (db, args) => db.Compilations(args.Scope(), false),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("jitSummary", typeof(CompilationTotal)), (db, args) => db.Compilations(args.Scope(), true),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("methodVersions", typeof(MethodVersion)), (db, args) => db.Optimization<MethodVersion>(args.Scope(), "versionsV1"),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("inliningDecisions", typeof(InlineDecision)), (db, args) => db.Optimization<InlineDecision>(args.Scope(), "inlineV1"),
            [[("path", typeof(string))],
             [("path", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("sourceLocations", typeof(SourceLocation)), (db, args) => db.Symbols(args, false),
            [[("path", typeof(string)), ("assembly", typeof(string)), ("symbols", typeof(string))]]),
        new(new("sourceHotspots", typeof(SourceSite)), (db, args) => db.Symbols(args, true),
            [[("path", typeof(string)), ("assembly", typeof(string)), ("symbols", typeof(string))],
             [("path", typeof(string)), ("assembly", typeof(string)), ("symbols", typeof(string)), ("processId", typeof(int)), ("startUs", typeof(long)), ("endUs", typeof(long))]]),
        new(new("comparisonQuality", typeof(ComparisonCheck)), (db, args) => db.Compare(args, "quality"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareHotspots", typeof(Difference)), (db, args) => db.Compare(args, "hotspots"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareAllocations", typeof(Difference)), (db, args) => db.Compare(args, "allocations"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareGc", typeof(Difference)), (db, args) => db.Compare(args, "gcPauses"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareContention", typeof(Difference)), (db, args) => db.Compare(args, "contentions"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareActivities", typeof(Difference)), (db, args) => db.Compare(args, "activities"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
        new(new("compareJit", typeof(Difference)), (db, args) => db.Compare(args, "jit"),
            [[("path", typeof(string)), ("candidate", typeof(string))],
             [("path", typeof(string)), ("candidate", typeof(string)), ("baselineProcessId", typeof(int)), ("baselineStartUs", typeof(long)), ("baselineEndUs", typeof(long)), ("candidateProcessId", typeof(int)), ("candidateStartUs", typeof(long)), ("candidateEndUs", typeof(long))]]),
    ];

    internal static readonly Relation[] All = [.. Relation.All, .. Entries.Select(e => e.Relation)];

    internal static AnalysisEntry? Find(string name) =>
        Entries.FirstOrDefault(e => e.Relation.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static Relation Resolve(string name) => Find(name)?.Relation ?? Relation.Find(name);

    internal static FileSystemPathValidator.Argument[] Paths(Relation relation) =>
        Find(relation.Name)?.Signatures[0].Select((arg, i) => (arg.Name, i))
            .Where(a => a.Name is "path" or "candidate" or "assembly" or "symbols")
            .Select(a => new FileSystemPathValidator.Argument(a.i, a.Name)).ToArray()
        ?? [new(0, "path")];
}

internal sealed class AnalysisArguments(int count) : IColumnValueVisitor
{
    private readonly object?[] values = new object?[count];

    public void Visit<T>(int columnIndex, in T value) => values[columnIndex] = value;

    internal string Text(int index) => (string)values[index]!;

    internal Selection[] Markers() =>
        [new(Text(1), Text(2) + "/Start", Text(3)), new(Text(1), Text(2) + "/Stop", Text(3))];

    internal long Number(int index) => Convert.ToInt64(values[index]);

    internal static bool IsTrace(string path) =>
        path.EndsWith(".nettrace", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".midx", StringComparison.OrdinalIgnoreCase);

    internal Window Scope(int start = 1)
    {
        if (count <= start)
            return default;
        int pid = Convert.ToInt32(values[start]);
        long lo = Convert.ToInt64(values[start + 1]);
        long hi = Convert.ToInt64(values[start + 2]);
        if (lo < 0 || hi <= lo)
            throw new AnalysisException("Supply a nonnegative start and a later exclusive end in microseconds.");
        return new(pid, lo, hi);
    }

    internal void Validate(AnalysisEntry entry)
    {
        var signature = entry.Signatures.SingleOrDefault(args => args.Length == count)
            ?? throw new ArgumentException($"Unsupported arguments for {entry.Relation.Name}.");
        for (int i = 0; i < count; i++)
        {
            if (signature[i].Type == typeof(string))
            {
                if (values[i] is not string text || string.IsNullOrWhiteSpace(text))
                    throw new ArgumentException($"Supply a nonempty {signature[i].Name}.");
            }
            else if (values[i] is not (int or long))
                throw new ArgumentException($"Supply an integer {signature[i].Name}.");
        }
    }
}
