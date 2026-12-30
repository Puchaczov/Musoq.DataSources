using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Musoq.DataSources.Search.Components.Testing;
using System.Text;
using System.Text.Json;
using Musoq.Converter;
using Musoq.Evaluator;
using Musoq.Schema.Optimization;
using static Musoq.DataSources.Search.Benchmarks.Measurements.SearchDeliveryLatencyMeasurement;

namespace Musoq.DataSources.Search.Benchmarks.Measurements;

internal static class SearchWorkloads
{
    [EventSource(Name = "Musoq-Observation-Probe")]
    private sealed class Phase : EventSource
    {
        internal static readonly Phase Log = new();
        [Event(1)]
        public void ExecutionStart() => WriteEvent(1);
        [Event(2)]
        public void ExecutionStop() => WriteEvent(2);
    }

    private sealed record Work(string Id, string Sql, long Expected);
    private sealed class Settings(int workers) : ISourceRuntimeSettingsResolver
    {
        public IReadOnlyDictionary<string, string> Resolve(SourceRuntimeSettingsResolutionRequest request) =>
            workers == 0 ? new Dictionary<string, string>() :
            new Dictionary<string, string> { ["search.max_parallelism"] = workers.ToString() };
    }

    internal static int Run(string[] args)
    {
        if (args is not [var output, var size, var cases, var parallelism, var repetitions])
            throw new ArgumentException("measure-workloads <new directory> <rows> <all or IDs separated by commas> <workers or 0> <repeats>");
        var n = int.Parse(size);
        var workers = int.Parse(parallelism);
        var repeats = int.Parse(repetitions);
        if (n is not (1000 or 10000 or 100000) || workers < 0 || repeats <= 0 || Directory.Exists(output))
            throw new ArgumentException("Expected 1000, 10000 or 100000 rows, nonnegative workers, positive trials and a fresh path.");
        var root = Directory.CreateDirectory(output).FullName;
        var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
        var selected = cases.Split(',').ToHashSet(StringComparer.Ordinal);
        try
        {
            var workloads = Create(data, n);
            if (cases == "stages")
            {
                SearchScanStages.Measure(root, Path.Combine(data, "gateway.log"), n, workers, repeats);
                return 0;
            }
            if (cases != "all" && !selected.IsSubsetOf(workloads.Select(w => w.Id)))
                throw new ArgumentException("Unknown workload");
            using var log = new StreamWriter(Path.Combine(root, "results.jsonl")) { AutoFlush = true };
            foreach (var work in workloads.Where(w => cases == "all" || selected.Contains(w.Id)))
                Measure(root, work, n, workers, repeats, log);
        }
        finally
        {
            Directory.Delete(data, true);
        }
        return 0;
    }

    private static Work[] Create(string data, int n)
    {
        var path = Path.Combine(data, "gateway.log");
        using (var file = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            for (var i = 0; i < n; i++)
            {
                var level = i % 997 == 16 ? "FAULT" : i % 2 == 0 ? "Notice" : "NOTICE";
                var suffix = i == n - 1 ? " last-request" : i % 31 == 0 ? " FAULX job=0999" : "";
                file.Write($"{level} job={i % 10000:D4} 2026-03-15T10:20:{i % 60:D2}Z route-{i % 9} {new string('x', 27 + i % 119)}{suffix}");
                if (i != n - 1)
                    file.Write(i % 5 == 0 ? "\r\n" : "\n");
            }
        }

        var tree = Directory.CreateDirectory(Path.Combine(data, "tree")).FullName;
        for (var f = 0; f < n / 25; f++)
        {
            var dir = Directory.CreateDirectory(Path.Combine(tree, $"module{f % 13}")).FullName;
            using var source = File.CreateText(Path.Combine(dir, $"service{f}.cs"));
            for (var j = 0; j < 25; j++)
                source.WriteLine($"// endpoint {j} αβ {(f % 7 == 0 && j == 6 ? "REVIEW REVIEW" : "ok")}");
        }
        File.WriteAllText(Path.Combine(tree, ".excluded"), "endpoint REVIEW");
        File.WriteAllText(Path.Combine(tree, ".gitignore"), "private.tmp");
        File.WriteAllText(Path.Combine(tree, "private.tmp"), "endpoint REVIEW");
        File.WriteAllText(Path.Combine(tree, "empty.cs"), "");
        var log = "r'" + path.Replace("'", "''") + "'";
        var dirArg = "r'" + tree.Replace("'", "''") + "'";
        const string regex = ", (Text: (Mode: 'regex'))";
        const string insensitive = ", (Text: (CaseMode: 'insensitive'))";
        var rare = (n - 17) / 997 + 1;
        var sparseFiles = (n / 25 + 6) / 7;
        return
        [
            new("S01", $"select Count(*) from search.lines({log}, 'OVERFLOW') s", 0),
            new("S02", $"select Count(*) from search.lines({log}, 'FAULT') s", rare),
            new("S03", $"select Count(*) from search.lines({log}, 'NOTICE') s", n / 2 - rare / 2),
            new("S04", $"select Count(*) from search.lines({log}, 'notice'{insensitive}) s", n - rare),
            new("S05", $"select Count(*) from search.lines({log}, 'FAULT job=[0-9]{{4}}'{regex}) s", rare),
            new("S06", $"select Count(*) from search.lines({log}, '^[A-Z]{{5}} [a-z]{{3}}=[0-9]{{4}}'{regex}) s", rare),
            new("S11", $"select Count(*) from search.lines({dirArg}, 'endpoint') s", n),
            new("S13", $"select Count(*) from search.lines({dirArg}, 'REVIEW') s", sparseFiles),
            new("S15", $"select Count(*) from search.files({dirArg}, 'REVIEW') s", sparseFiles),
            new("S16", $"select Sum(s.MatchingLineCount) from search.counts({dirArg}, 'REVIEW') s", sparseFiles),
            new("S17", $"select Count(*) from search.matches({dirArg}, 'REVIEW') s", 2 * sparseFiles),
            new("S18", $"select s.LineNumber from search.lines({log}, 'FAULT') s take 1", 17),
            new("Full", $"select s.LineNumber, s.LineText, s.OccurrenceCount from search.lines({log}, 'NOTICE') s", n / 2 - rare / 2),
            new("Residual", $"select Count(*) from search.lines({log}, 'FAULT') s where s.LineNumber > 17", rare - 1),
            new("Ordered", $"select s.LineNumber from search.lines({log}, 'FAULT') s order by s.LineNumber desc take 1", 17 + (rare - 1) * 997),
            new("Late", $"select s.LineNumber from search.lines({log}, 'last-request') s take 1", n),
            new("Totals", $"select Sum(s.MatchingLineCount) from search.counts({log}, 'notice'{insensitive}) s", n - rare),
            new("Sensitive", $"select Sum(s.MatchingLineCount) from search.counts({log}, 'NOTICE') s", n / 2 - rare / 2),
            new("Regex", $"select Sum(s.MatchingLineCount) from search.counts({log}, 'FAULT job=[0-9]{{4}}'{regex}) s", rare)
        ];
    }

    private static void Measure(string root, Work work, int n, int workers, int repeats, TextWriter log)
    {
        var options = new CompilationOptions(ParallelizationMode.Full,
            usePrimitiveTypeValidation: true, sourceRuntimeSettingsResolver: new Settings(workers));
        var id = "Workload" + work.Id;
        var provider = new SearchSchemaProvider();
        var logger = BenchmarkLoggerResolver.Instance;
        if (Environment.GetEnvironmentVariable("MUSOQ_SEARCH_INSPECT") == "1")
        {
            var inspection = InstanceCreator.CompileForInspection(work.Sql, id, provider, logger, options);
            File.WriteAllLines(Path.Combine(root, id + ".txt"),
                [work.Sql, inspection.LogicalPlanText, inspection.PhysicalPlanText, inspection.PlanningText,
                 inspection.ExecutionPlanText, inspection.GeneratedCSharpCode]);
            var built = InstanceCreator.CompileArtifactWithDiagnostics(work.Sql, id, provider, logger, options);
            var artifact = built.Artifact ?? throw new InvalidDataException(string.Join(", ", built.Diagnostics));
            File.WriteAllBytes(Path.Combine(root, id + ".dll"), artifact.AssemblyBytes);
        }
        using var compiled = InstanceCreator.CompileForExecution(work.Sql, id, provider, logger, options);
        var metrics = new ConcurrentDictionary<string, long>();
        void Add(string name, long delta) => metrics.AddOrUpdate(name, delta, (_, old) => old + delta);
        using var process = Process.GetCurrentProcess();
        for (var trial = -3; trial < repeats; trial++)
        {
            using var hooks = trial == -3 ? SearchTestHooks.Install(new SearchTestHooksState
            {
                Measure = Add,
                BeforeContentOpen = _ => Add("opens", 1)
            }) : null;
            if (trial == 0) Phase.Log.ExecutionStart();
            var cpu = process.TotalProcessorTime;
            var bytes = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            using var rows = compiled.Run().GetEnumerator();
            var available = rows.MoveNext();
            var firstMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long? value;
            if (work.Id == "Full")
            {
                value = 0;
                while (available)
                {
                    var row = rows.Current;
                    var number = row.GetValue<long>(0);
                    if (number % 2 != 0 || (number - 1) % 997 == 16 ||
                        !row.GetValue<string>(1).StartsWith("NOTICE job=", StringComparison.Ordinal) ||
                        row.GetValue<long>(2) != 1)
                        throw new InvalidDataException("Incorrect line projection.");
                    value++;
                    available = rows.MoveNext();
                }
            }
            else
            {
                if (!available) throw new InvalidDataException("Missing result.");
                value = work.Sql.StartsWith("select Sum", StringComparison.Ordinal)
                    ? rows.Current.GetValue<long?>(0)
                    : rows.Current.GetValue<long>(0);
                if (rows.MoveNext()) throw new InvalidDataException("Unexpected extra row.");
            }
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            if (trial == repeats - 1) Phase.Log.ExecutionStop();
            if (value != work.Expected)
                throw new InvalidDataException($"{work.Id} expected {work.Expected}, got {value}.");
            log.WriteLine(JsonSerializer.Serialize(new { work.Id, n, workers, trial, ms, firstMs, allocated, cpuMs, value, counters = trial == -3 ? metrics : null }));
        }
    }
}
