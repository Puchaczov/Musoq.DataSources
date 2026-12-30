using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text.Json;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Harness;

/// <summary>Warm execution of synthetic UTF-8 telemetry through the production CSV source.</summary>
internal static class TextEventProbe
{
    private sealed class Provider : SeparatedValuesSchema, ISchemaProvider
    {
        public ISchema GetSchema(string name) => this;
    }

    private sealed record Workload(string Name, string Fields, string Predicate, Func<int, bool> Matches);

    private static IEnumerable<Workload> Workloads()
    {
        const string prefix = "Channel: until '::', ";
        yield return new("Scan", "", "r.Message is not null", _ => true);
        yield return new("Delimiter", "Tag: until ':'", "p.Tag = 'HEAT'", i => i % 2 == 0);
        yield return new("Escaped", prefix + "Tag: between '<' '>' escaped", "p.Tag = 'a>b'", i => i % 4 == 0);
        yield return new("Fixed", "Tag: chars[4]", "p.Tag = 'HEAT'", i => i % 2 == 0);
        yield return new("Malformed", "Tag: until '::'", "p.Tag is not null", _ => true);
        yield return new("Optional", prefix + "Tag: optional between '<' '>'", "p.Tag = 'ok'", i => i % 4 == 1);
        yield return new("Regex", "Tag: pattern '[A-Z]{4}'", "p.Tag = 'HEAT'", i => i % 2 == 0);
        yield return new("Unicode", "Tag: until '::'", "p.Body like '%京都'", i => i % 3 == 0);
    }

    [EventSource(Name = "Musoq-Observation-Probe")]
    private sealed class Phase : EventSource
    {
        internal static readonly Phase Log = new();

        [Event(1)]
        public void ExecutionStart() => WriteEvent(1);

        [Event(2)]
        public void ExecutionStop() => WriteEvent(2);
    }

    internal static int Run(string directory, int rounds, string? name = null, int? rowCount = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rounds, 3);
        var sizes = new[] { 1_000, 10_000, 100_000 };
        if (rowCount.HasValue && !sizes.Contains(rowCount.Value))
            throw new ArgumentOutOfRangeException(nameof(rowCount));
        var cases = Workloads().Where(workload => name == null || workload.Name == name).ToArray();
        if (cases.Length == 0)
            throw new ArgumentException("Unknown text workload.", nameof(name));
        foreach (var size in sizes.Where(n => rowCount == null || n == rowCount))
            RunGroup(directory, rounds, size, cases);
        return 0;
    }

    internal static int RunSequence(string directory, int rounds, string order)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rounds, 3);
        var sizes = new[] { 1_000, 10_000, 100_000 };
        var cases = Workloads().ToArray();
        switch (order)
        {
            case "reverse":
                Array.Reverse(sizes);
                Array.Reverse(cases);
                break;
            case "shuffle":
                var random = new Random(7301);
                random.Shuffle(sizes);
                random.Shuffle(cases);
                break;
            case "repeat":
                RunGroup(directory, rounds, 10_000, Enumerable.Repeat(cases.Single(w => w.Name == "Scan"), 8));
                return 0;
            case "boundary":
                foreach (var quoted in new[] { false, true })
                foreach (var target in new[] { (1 << 20) - 1, 1 << 20, (1 << 20) + 1 })
                    RunGroup(directory, rounds, 10_000, cases, target, quoted);
                return 0;
            default:
                throw new ArgumentException("Expected reverse, shuffle, repeat or boundary.", nameof(order));
        }

        foreach (var size in sizes)
            RunGroup(directory, rounds, size, cases);
        return 0;
    }

    private static void RunGroup(string directory, int rounds, int size, IEnumerable<Workload> cases,
        int? target = null, bool quoted = false)
    {
        Directory.CreateDirectory(directory);
        var path = Path.GetFullPath(Path.Combine(directory, $"events-{size}-{Guid.NewGuid():N}.csv"));
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.WriteLine("Message");
                if (target is int bytes)
                    WriteBoundary(writer, size, bytes, quoted);
                else
                    for (var i = 0; i < size; i++)
                        writer.WriteLine(Message(i));
            }

            var length = new FileInfo(path).Length;
            if (target.HasValue && length != target.Value)
                throw new InvalidDataException($"Expected {target} bytes but generated {length}.");
            var sequence = 0;
            foreach (var workload in cases)
                Measure(path, size, workload, rounds, length, quoted, sequence++);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void WriteBoundary(StreamWriter writer, int size, int target, bool quoted)
    {
        // Keep truncated records and the prefix/suffix predicates unchanged. Vary only the payload.
        var lines = new string[size];
        var padding = target - writer.Encoding.GetByteCount("Message" + writer.NewLine);
        var remaining = 0;
        for (var i = 0; i < size; i++)
        {
            var line = Message(i);
            if (line != "!")
            {
                if (quoted)
                    line = "\"" + line.Insert(line.Length - 2, ",\"\"x\"\"") + "\"";
                remaining++;
            }
            lines[i] = line;
            padding -= writer.Encoding.GetByteCount(line) + writer.NewLine.Length;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(padding);
        foreach (var line in lines)
        {
            if (line == "!")
            {
                writer.WriteLine(line);
                continue;
            }

            var extra = padding / remaining--;
            padding -= extra;
            writer.WriteLine(line.Insert(line.Length - (quoted ? 3 : 2), new string('~', extra)));
        }
    }

    private static string Message(int i)
    {
        if (i % 17 == 0)
            return "!";
        var field = (i % 4) switch
        {
            0 => @"<a\>b>",
            1 => "<ok>",
            2 => @"<a\\b>",
            _ => ""
        };
        return (i % 2 == 0 ? "HEAT::" : "COOL::") + field + i.ToString("D6", CultureInfo.InvariantCulture)
            + new string('~', i * 19 % 101) + (i % 3 == 0 ? "Ω🌿京都" : "e\u0301Bergen");
    }

    private static void Measure(string path, int size, Workload workload, int rounds, long length, bool quoted, int sequence)
    {
        var delivery = Environment.GetEnvironmentVariable("MUSOQ_CSV_DELIVERY") == "1"
            ? new TextDeliveryProbe()
            : null;
        var scan = workload.Fields.Length == 0;
        var definition = scan ? "" : $"text EventData {{ {workload.Fields}, Body: rest }};";
        var apply = scan ? "" : "cross apply TryParse<EventData>(r.Message) p";
        var sql = $$"""
            table EventRow { Message: string };
            couple separatedvalues.comma with table EventRow as Events;
            {{definition}}
            select Count(*) as Hits from Events('{{path.Replace(Path.DirectorySeparatorChar, '/').Replace("'", "''")}}', true, 0) r
            {{apply}} where {{workload.Predicate}}
            """;
        var settings = EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(new Dictionary<string, string>());
        using var query = InstanceCreatorHelpers.CompileForExecution(
            sql, Guid.NewGuid().ToString("N"), delivery?.CreateProvider() ?? new Provider(), settings);
        var expected = Enumerable.Range(0, size).LongCount(i => (scan || i % 17 != 0) && workload.Matches(i));
        // Warm both the generated query and provider tiered code. Capture
        // collection counts outside the execution interval for attribution.
        for (var round = -25; round < rounds; round++)
        {
            if (round == 0)
                Phase.Log.ExecutionStart();
            var gen0 = GC.CollectionCount(0);
            var gen2 = GC.CollectionCount(2);
            var bytes = GC.GetTotalAllocatedBytes(true);
            delivery?.Begin();
            var start = Stopwatch.GetTimestamp();
            var rows = query.Run().ToList();
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
            gen0 = GC.CollectionCount(0) - gen0;
            gen2 = GC.CollectionCount(2) - gen2;
            var hits = rows.Single().GetValue<long>(0);
            if (hits != expected)
                throw new InvalidDataException($"{workload.Name} at {size} returned {hits}, expected {expected}.");
            if (round >= 0)
                Console.WriteLine(JsonSerializer.Serialize(new { size, workload.Name, round, hits, ms, allocated, gen0, gen2, length, quoted, sequence, delivery = delivery?.Report() }));
        }
        Phase.Log.ExecutionStop();
    }
}
