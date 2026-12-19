using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Musoq.DataSources.Search.Components.Bytes;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Many;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Traversal;
using Musoq.DataSources.Search.Sources;

namespace Musoq.DataSources.Search.Benchmarks.Measurements;

/// <summary>
/// Runs production sources with generated fixtures. Use kind:size:patterns,
/// where size is the number of 64-byte rows in units of 16,384, or the file
/// count for repo, sequential and traversal. For hits, the third argument sets the
/// exact number of hits. For repo, it sets the worker count.
/// For length, it sets the literal length (1 to 63).
/// Set MUSOQ_SEARCH_PAIRED=1 only when a
/// controller exchanges ready/run lines with each trial on standard I/O.
/// </summary>
internal static class ProductionScanMeasurement
{
    internal static int Run(IEnumerable<string> scenarios)
    {
        foreach (var scenario in scenarios.DefaultIfEmpty("absent"))
        {
            var directory = Directory.CreateTempSubdirectory("search-production-");
            try
            {
                Measure(directory.FullName, scenario);
            }
            finally
            {
                directory.Delete(true);
            }
        }
        return 0;
    }

    private static void Measure(string root, string scenario)
    {
        var parts = scenario.Split(':');
        var kind = parts[0];
        var size = parts.Length > 1 ? int.Parse(parts[1]) : 4;
        var patterns = parts.Length > 2 ? int.Parse(parts[2]) : 8;
        if (size <= 0 || patterns <= 0 || parts.Length > 3)
            throw new ArgumentException($"Invalid production scenario: {scenario}");
        var repository = kind is "repo" or "sequential" or "traversal";
        var files = repository ? size : 1;
        var lines = repository ? 64 : checked(size * 16384);
        var path = Path.Combine(root, "0.txt");
        long expected = 0;
        using (var stream = File.Create(path))
        {
            var row = Encoding.UTF8.GetBytes((kind == "unicode" ? "source🦊日本語" : "source").PadRight(63, 'x') + "\n");
            if (kind is "long" or "unbroken") row[^1] = (byte)'x';
            if (kind == "hits" && patterns > lines || kind == "length" && patterns > 63)
                throw new ArgumentOutOfRangeException(nameof(patterns));
            var hit = kind == "length" ? Encoding.ASCII.GetBytes(new string('N', patterns)) : "Needle"u8.ToArray();
            for (var i = 0; i < lines; i++)
            {
                if (kind is "dense" or "counts" || (kind == "hits" ? i < patterns : kind == "late" ? i == lines - 1 : kind != "absent" && i % 1024 == 0))
                {
                    stream.Write(hit);
                    stream.Write(row.AsSpan(hit.Length));
                    expected++;
                }
                else stream.Write(row);
            }
            if (kind == "binary") stream.WriteByte(0);
            if (kind == "malformed") stream.WriteByte(255);
        }
        for (var i = 1; i < files; i++) File.Copy(path, Path.Combine(root, $"{i}.txt"));
        expected *= files;
        if (kind == "binary") expected = 0;
        var context = SearchDeliveryLatencyMeasurement.CreateExecutionContext(
            kind == "sequential", kind == "repo" && parts.Length == 3 ? patterns : null);
        using var compiled = kind == "sql" ? SearchDeliveryLatencyMeasurement.Compile(root, "Needle", "production") : null;
        var inputBytes = new FileInfo(path).Length * files;
        using var process = Process.GetCurrentProcess();
        var paired = Environment.GetEnvironmentVariable("MUSOQ_SEARCH_PAIRED") == "1";
        for (var trial = -3; trial < (kind == "long" ? -2 : 7); trial++)
        {
            if (paired)
            {
                Console.WriteLine("ready");
                if (Console.ReadLine() != "run")
                    throw new InvalidOperationException("Paired measurement controller disconnected.");
            }
            var metrics = new ConcurrentDictionary<string, long>();
            void Add(string name, long n) => metrics.AddOrUpdate(name, n, (_, old) => old + n);
            using var hooks = trial == -3 ? SearchTestHooks.Install(new SearchTestHooksState
            {
                Measure = Add, BeforeContentOpen = _ => Add("opens", 1)
            }) : null;
            var cpu = process.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var timer = Stopwatch.StartNew();
            double? first = null;
            long rows = 0;
            void Consume<T>(IEnumerable<IEnumerable<T>> chunks)
            {
                foreach (var chunk in chunks)
                foreach (var item in chunk)
                {
                    first ??= timer.Elapsed.TotalMilliseconds;
                    if (item is Entities.SearchCount count)
                    {
                        if (count.MatchingLineCount != expected || count.BytesScanned != inputBytes)
                            throw new InvalidDataException("Matching lines or byte accounting changed.");
                        rows += count.OccurrenceCount;
                    }
                    else
                    {
                        rows++;
                    }
                }
            }
            switch (kind)
            {
                case "traversal":
                    foreach (var file in SearchFileTraversal.Enumerate(root, default))
                    {
                        first ??= timer.Elapsed.TotalMilliseconds;
                        rows++;
                    }
                    break;
                case "sql":
                    using (var table = compiled!.Run())
                    foreach (var row in table) { first ??= timer.Elapsed.TotalMilliseconds; rows++; }
                    break;
                case "files":
                    Consume(new SearchFilesSource(root, "Needle", context).Chunks);
                    expected = 1;
                    break;
                case "counts":
                    Consume(new SearchCountsSource(root, "Needle", context).Chunks);
                    break;
                case "mask-anchor": case "mask-nibbles":
                    if (patterns > 63)
                        throw new ArgumentOutOfRangeException(nameof(patterns));
                    var values = Encoding.ASCII.GetBytes("source".PadRight(63, 'x'))[..patterns];
                    var masks = Enumerable.Repeat((byte)0xfe, patterns).ToArray();
                    if (kind == "mask-anchor")
                        masks.AsSpan(0, Math.Min(6, patterns - 1)).Fill(255);
                    // Many potential starts, all fail the last masked byte.
                    values[^1] = 0;
                    expected = 0;
                    Consume(new SearchBytesSource(root, new SearchBytePattern(values, masks), context).Chunks);
                    break;
                case "masked":
                    Consume(new SearchBytesSource(root, SearchBytePatternParser.ParseHex("4E65??646C65", null), context).Chunks);
                    break;
                case "bytes":
                    Consume(new SearchBytesSource(root, SearchBytePatternParser.ParseHex("4E6565646C65", null), context).Chunks);
                    break;
                case "long":
                case "many":
                case "regex":
                    var request = new SearchManyRequest(Enumerable.Range(0, patterns).Select(i =>
                        new SearchManyPattern($"p{i}", i == 0 ? "Needle" : $"Missing{i}z",
                            kind == "regex" ? SearchPatternMode.Regex : SearchPatternMode.Literal)));
                    Consume(new SearchManySource(root, request, context).Chunks);
                    break;
                case "length":
                    Consume(new SearchMatchesSource(root, new string('N', patterns), context).Chunks);
                    break;
                case "unbroken": case "hits":
                case "late": case "absent": case "dense": case "unicode": case "repo": case "sequential": case "binary": case "malformed": case "rare":
                    Consume(new SearchMatchesSource(root, "Needle", context).Chunks);
                    break;
                default: throw new ArgumentException(scenario);
            }
            timer.Stop();
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            if (rows != expected) throw new InvalidDataException($"{scenario}: {rows} != {expected}");
            if (paired || trial >= 0 || hooks != null)
                Console.WriteLine(JsonSerializer.Serialize(new { scenario, inputBytes, trial, rows, first, ms = timer.Elapsed.TotalMilliseconds,
                    cpu = (process.TotalProcessorTime - cpu).TotalMilliseconds, bytes, metrics }));
        }
    }
}
