using System.Buffers.Binary;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text.Json;
using Musoq.DataSources.Os.Files;
using Musoq.Runtime;

namespace Musoq.DataSources.Os.Benchmarks;

internal static class Program
{
    private static void Main(string[] args)
    {
        if (args is ["prepare", var destination, var number])
        {
            Frames.Prepare(destination, int.Parse(number));
            return;
        }

        if (args.Length != 5)
            throw new ArgumentException("Expected prepare ROOT FILES or MODE ROOT REDUCTION WORKERS REPEATS|OUTPUT.");

        var mode = args[0];
        var reduction = Enum.Parse<Reduction>(args[2]);
        var workers = int.Parse(args[3]);
        var path = Path.GetFullPath(Path.Combine(args[1], reduction == Reduction.Malformed ? "mixed" : "good"));
        var files = new DirectoryInfo(path).GetFiles();
        if (files.Length == 0)
            throw new InvalidDataException("No files.");

        var resident = mode == "resident" ? files.Select(file => File.ReadAllBytes(file.FullName)).ToArray() : null;
        var queries = new Queries(path, reduction, workers, resident);
        if (mode == "inspect")
        {
            queries.Inspect(args[4]);
            return;
        }

        var repeats = int.Parse(args[4]);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(repeats);
        var bytes = files.Sum(file => file.Length);
        IEnumerable<byte[]> ReadFiles() => Directory.EnumerateFiles(path).Select(File.ReadAllBytes);
        var expected = Frames.Read(ReadFiles(), reduction);
        var rejected = reduction == Reduction.Malformed ? (files.Length + 15) / 17 : 0;
        if (expected.Count != (long)(files.Length - rejected) * Frames.Records)
            throw new InvalidDataException($"Unexpected record count {expected.Count}.");

        var entities = files.Select(file => new FileEntity(file, path)).ToArray();
        var library = new OsLibrary();
        using var query = mode is "sql" or "resident" or "full" ? queries.Compile(mode == "full") : null;
        Func<Totals> run = mode switch
        {
            "sql" or "resident" => () =>
            {
                var row = query!.Run().Single();
                return new Totals(row.GetValue<long>(0), row.GetValue<long?>(1));
            },
            "raw" => () => Frames.Read(ReadFiles(), reduction),
            "enumerate" => () => new Totals(Directory.EnumerateFiles(path).LongCount(), null),
            "read" => () => new Totals(entities.Length, entities.Sum(file =>
                library.GetFileBytes(file)?.LongLength ?? throw new IOException(file.FullPath))),
            "full" when files.Length == 1 && reduction == Reduction.Header
                => VerifyProjection(query!, File.ReadAllBytes(files[0].FullName)),
            _ => throw new ArgumentException("Unknown mode or unsupported full-output control.")
        };
        if (mode is "enumerate" or "read")
            expected = new Totals(files.Length, mode == "read" ? bytes : null);

        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var samples = new List<Sample>(repeats);
        for (var trial = -3; trial < repeats; trial++)
        {
            if (trial == 0)
                Phase.Log.ExecutionStart();
            var cpu = process.TotalProcessorTime;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            var actual = run();
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocatedBytes = GC.GetTotalAllocatedBytes(true) - allocated;
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            if (trial == repeats - 1)
                Phase.Log.ExecutionStop();
            if (actual != expected)
                throw new InvalidDataException($"Expected {expected}, got {actual}.");
            if (trial >= 0)
                samples.Add(new Sample(ms, cpuMs, allocatedBytes));
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            mode, reduction = reduction.ToString(), workers, files = files.Length, bytes, expected, samples
        }));
    }

    private static Func<Totals> VerifyProjection(CompiledQuery query, byte[] bytes) => () =>
    {
        var offset = 0;
        long count = 0;
        long sum = 0;
        foreach (var row in query.Run())
        {
            var data = bytes.AsSpan(offset);
            var value = row.GetValue<int>(2);
            if (row.GetValue<byte>(0) != data[0] || row.GetValue<byte>(1) != data[1] ||
                value != BinaryPrimitives.ReadInt32LittleEndian(data[2..]) ||
                !data.Slice(7, data[6]).SequenceEqual(row.GetValue<byte[]>(3)))
                throw new InvalidDataException($"Incorrect row {count}.");
            count++;
            sum += value;
            offset += 7 + data[6];
        }
        return new Totals(count, sum);
    };

    private sealed record Sample(double Ms, double CpuMs, long AllocatedBytes);

    [EventSource(Name = "Musoq-Observation-Probe")]
    private sealed class Phase : EventSource
    {
        internal static readonly Phase Log = new();

        [Event(1)]
        public void ExecutionStart() => WriteEvent(1);

        [Event(2)]
        public void ExecutionStop() => WriteEvent(2);
    }
}
