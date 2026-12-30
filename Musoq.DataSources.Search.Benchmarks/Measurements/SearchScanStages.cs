using System.Diagnostics;
using System.Text.Json;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Text;
using Musoq.DataSources.Search.Sources;

namespace Musoq.DataSources.Search.Benchmarks.Measurements;

// The raw scanner uses the decoded path. File sources may fuse validation with UTF-8 scanning.
internal sealed class SearchScanStages : ISearchTextScanSink
{
    public bool NeedsByteCoordinates => false;
    public bool NeedsLineText => false;
    public bool NeedsMatchText => false;
    public bool NeedsCaptures => false;
    public bool NeedsLineCompletion => false;
    public long RowsEmitted { get; private set; }

    public bool AcceptMatch(MatchSpan span)
    {
        RowsEmitted++;
        return false;
    }

    public bool HasMatchesOnLine(long lineNumber) => false;
    public void CompleteLine(long lineNumber, string? lineText, long? byteOffset) { }

    internal static void Measure(string root, string path, int n, int workers, int repeats)
    {
        using var log = File.CreateText(Path.Combine(root, "results.jsonl"));
        var rare = (n - 17) / 997 + 1;
        Check("S04", SearchRequest.Create(path, "notice", caseMode: "insensitive"), n - rare);
        Check("S05", SearchRequest.CreateRegex(path, "FAULT job=[0-9]{4}"), rare);
        Check("S06", SearchRequest.CreateRegex(path, "^[A-Z]{5} [a-z]{3}=[0-9]{4}"), rare);

        void Check(string id, SearchRequest request, int expected)
        {
            var context = SearchDeliveryLatencyMeasurement.CreateExecutionContext(workers: workers);
            Time(id + "-decoded", () => Scan(request));
            Time(id + "-counts", () => new SearchCountsSource(request, context)
                .Chunks.SelectMany(c => c).Single().MatchingLineCount);
            Time(id + "-lines", () => new SearchLinesSource(request, context)
                .Chunks.Sum(c => (long)c.Count));

            void Time(string Id, Func<long> run)
            {
                for (var trial = -3; trial < repeats; trial++)
                {
                    var bytes = GC.GetTotalAllocatedBytes(true);
                    var start = Stopwatch.GetTimestamp();
                    var value = run();
                    var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
                    if (value != expected)
                        throw new InvalidDataException($"{Id} expected {expected}, got {value}.");
                    log.WriteLine(JsonSerializer.Serialize(new { Id, n, workers, trial, ms, allocated, value }));
                }
            }
        }
    }

    private static long Scan(SearchRequest request)
    {
        using var buffer = SearchCharBuffer.Rent();
        var sink = new SearchScanStages();
        TextReader Open(string path) => SearchTextReader.Open(path, request.EncodingMode);
        if (request.PatternMode == SearchPatternMode.Regex)
            SearchRegexScanner.ScanFile(SearchRegexBackend.Compile(request.Literal, request.CaseMode),
                request.Root, buffer, false, request.EncodingMode, request.RecordMode, request.MaxRecordBytes,
                default, Open, sink);
        else
            SearchTextScanner.ScanFile(new LiteralMatcher(request.Literal, request.CaseMode, false),
                request.Root, buffer, [], default, Open, sink);
        return sink.RowsEmitted;
    }
}
