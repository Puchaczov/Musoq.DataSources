using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Musoq.DataSources.Tests.Common;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Harness;

internal static class ObservationProbe
{
    internal static int Run(string folder, int iterations)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(iterations, 3);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Directory.CreateDirectory(folder);
        foreach (var size in new[] { 100, 10_000, 100_000 })
        foreach (var wide in size == 100_000 ? new[] { false, true } : new[] { false })
        {
            var path = Path.GetFullPath(Path.Combine(folder, $"observations-{size}-{wide}.csv"));
            var padding = wide ? ";" + new string('x', 704) : "";
            using (var writer = File.CreateText(path))
            {
                writer.WriteLine("Station;Temperature" + (wide ? ";Padding" : ""));
                for (var i = 0; i < size; i++)
                    writer.WriteLine($"S{i % 413:D3};{(i * 97 % 1999 - 999) / 10m:F1}{padding}");
            }

            foreach (var workers in new[] { 0, 1, Environment.ProcessorCount }.Distinct())
            foreach (var smallBlocks in !wide && size == 100_000 && workers > 1 ? new[] { false, true } : new[] { false })
            foreach (var variant in new[] { "decimal", "positive", "double", "parallel" })
                Measure(path, size, wide, smallBlocks, workers, variant, iterations);
        }
        return 0;
    }

    private static void Measure(string path, int size, bool wide, bool smallBlocks, int workers, string variant, int iterations)
    {
        var type = variant is "double" or "parallel" ? "double" : "decimal";
        var avg = variant == "parallel" ? "ParallelAvg" : "Avg";
        var filter = variant == "positive" ? "where Temperature > 0" : "";
        var extra = wide ? ", Padding: string" : "";
        var sql = $$"""
            table Measurements { Station: string, Temperature: {{type}}{{extra}} };
            couple separatedvalues.semicolon with table Measurements as Observations;
            select Station, Min(Temperature) as Low, {{avg}}(Temperature) as MeanValue,
                Max(Temperature) as High, Count(*) as Samples
            from Observations('{{path.Replace(Path.DirectorySeparatorChar,'/').Replace("'", "''")}}', true, 0)
            {{filter}} group by Station order by Station
            """;
        var settings = EnvironmentVariablesHelpers.CreateMockedEnvironmentVariables(
            new Dictionary<string, string> { ["separatedvalues.max_parallelism"] = workers.ToString(CultureInfo.InvariantCulture) });
        var schema = new InstrumentedSchema(smallBlocks);
        using var query = InstanceCreatorHelpers.CompileForExecution(sql, Guid.NewGuid().ToString("N"), schema, settings);
        var expected = Enumerable.Range(0, size)
            .Select(i => (Station: $"S{i % 413:D3}", Temperature: (i * 97 % 1999 - 999) / 10m))
            .Where(x => variant != "positive" || x.Temperature > 0)
            .GroupBy(x => x.Station, x => x.Temperature).OrderBy(g => g.Key).ToArray();
        var orderedMeans = variant == "double" ? expected.Select(OrderedMean).ToArray() : null;
        using var process = Process.GetCurrentProcess();
        for (var round = -2; round < iterations; round++)
        {
            schema.Counters = new Counters();
            var cpu = process.TotalProcessorTime;
            var bytes = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            var rows = query.Run().ToList();
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
            var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
            if (rows.Count != expected.Length) throw new InvalidDataException("Unexpected group count");
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var values = expected[i];
                if (row.GetValue<string>(0) != values.Key || row.GetValue<long>(4) != values.LongCount())
                    throw new InvalidDataException("Wrong group or count");
                if (orderedMeans is not null &&
                    (row.GetValue<double?>(2) is not double observed ||
                     BitConverter.DoubleToInt64Bits(observed) != BitConverter.DoubleToInt64Bits(orderedMeans[i])))
                    throw new InvalidDataException("Ordered average changed");
                var numeric = new[] { values.Min(), values.Average(), values.Max() };
                for (var j = 0; j < numeric.Length; j++)
                {
                    if (type == "decimal" ? row.GetValue<decimal?>(j + 1) != numeric[j]
                        : !(Math.Abs((row.GetValue<double?>(j + 1) ?? double.NaN) - (double)numeric[j]) <= 1e-8))
                        throw new InvalidDataException("Unexpected aggregate");
                }
            }
            if (round >= 0)
                Console.WriteLine(JsonSerializer.Serialize(new { size, wide, smallBlocks, workers, variant, round, ms, allocated, cpuMs, schema.Counters }));
        }
    }

    private static double OrderedMean(IEnumerable<decimal> readings)
    {
        double sum = 0;
        long count = 0;
        foreach (var reading in readings)
        {
            sum += double.Parse(reading.ToString("F1", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            count++;
        }
        return sum / count;
    }

    private sealed class Counters
    {
        public bool AcceptedPredicate { get; set; }
        public bool Offered { get; set; }
        public bool Accepted { get; set; }
        public int Committed { get; set; }
        public int Rejected { get; set; }
        public int Chunks { get; set; }
    }

    private sealed class InstrumentedSchema : SeparatedValuesSchema, ISchemaProvider, IQueryScopedRowSourceSchema
    {
        // Exercise multiple blocks on narrow inputs without changing production scheduling.
        public InstrumentedSchema(bool smallBlocks)
            : base(smallBlocks
                ? new SeparatedValuesPipelineModules(
                    SeparatedValuesPipelineModules.Default.SchemaResolver,
                    new SeparatedValuesScanPipeline(new SeparatedValuesParallelBlockScanPipeline(blockSize: 64 * 1024)))
                : SeparatedValuesPipelineModules.Default)
        {
        }

        public Counters Counters { get; set; } = new();
        public ISchema GetSchema(string name) => this;

        public new RowSource<T> GetQueryScopedRowSource<T, TM, TA>(
            string name, QueryScopedRowSourceRequest request, TA parameters)
            where TM : struct, IQueryRowMaterializer<T>
            where TA : struct, ISourceArguments
        {
            Counters.AcceptedPredicate = request.ExecutionContext.Plan.AcceptedPredicate is not null;
            return new Observed<T>(base.GetQueryScopedRowSource<T, TM, TA>(name, request, parameters), Counters);
        }
    }

    private sealed class Observed<T>(RowSource<T> source, Counters counters) : RowSource<T>, IPartitionedRowSource<T>
    {
        public override IEnumerable<IReadOnlyList<T>> Chunks
        {
            get
            {
                foreach (var chunk in source.Chunks)
                {
                    counters.Chunks++;
                    yield return chunk;
                }
            }
        }

        public bool TryConsumePartitions(IOrderedPartitionConsumer<T> consumer, int maximumParallelism, CancellationToken token)
        {
            counters.Offered = true;
            return counters.Accepted = source is IPartitionedRowSource<T> supported &&
                supported.TryConsumePartitions(new ObservedConsumer<T>(consumer, counters), maximumParallelism, token);
        }
    }

    private sealed class ObservedConsumer<T>(IOrderedPartitionConsumer<T> inner, Counters counters) : IOrderedPartitionConsumer<T>
    {
        public IRowPartition<T> CreatePartition() => inner.CreatePartition();
        public void ConsumeSerial(scoped in T row) => inner.ConsumeSerial(in row);
        public bool TryCommit(IRowPartition<T> partition)
        {
            var ok = inner.TryCommit(partition);
            if (ok) counters.Committed++;
            else counters.Rejected++;
            return ok;
        }
    }
}
