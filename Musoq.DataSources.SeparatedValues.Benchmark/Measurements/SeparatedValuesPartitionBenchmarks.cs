using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging.Abstractions;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.SeparatedValues.Sources;
using Musoq.DataSources.Tests.Common;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Measurements;

/// <summary>Same projected shape and partition sink, with or without typed field reads.</summary>
[MemoryDiagnoser]
public class SeparatedValuesPartitionBenchmarks
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"partition-{Guid.NewGuid():N}.csv");
    private QueryScopedRowSourceRequest _request = null!;
    private long _expected;
    private bool _verify;

    [Params("repeated", "distinct", "wide", "quoted")]
    public string Shape { get; set; } = "repeated";

    [Params(1_000_000)]
    public int Rows { get; set; }

    internal int Depth { get; set; } = SeparatedValuesParallelBlockScanPipeline.DefaultIoDepth;
    internal int Blocks { get; private set; }
    internal long IdleTicks { get; private set; }
    internal bool Observe { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        try
        {
            WriteInput();
            var columns = new ISchemaColumn[]
            {
                new SchemaColumn("Code", 0, typeof(string)),
                new SchemaColumn("Balance", 1, typeof(decimal?)),
                new SchemaColumn("Units", 2, typeof(int?)),
                new SchemaColumn("Rate", 3, typeof(double?)),
                new SchemaColumn("Sequence", 4, typeof(long?))
            };
            var width = Shape == "wide" ? columns.Length : 2;
            var selected = columns[..width];
            var settings = new Dictionary<string, string>
            {
                [SeparatedValuesParallelScanOptions.MaximumParallelismSettingName] =
                    Math.Max(Environment.ProcessorCount, 2).ToString(CultureInfo.InvariantCulture)
            };
            var metadata = new SourceMetadataContext(
                "partitions", CancellationToken.None, columns, settings, NullLogger.Instance);
            var schema = new SeparatedValuesSchema();
            _ = schema.DescribeSource(
                "comma", new SourceDescribeContext(SourceIdentity.Empty, metadata), _path, true, 0);
            var plan = schema.TryPlanSource("comma", new SourcePlanRequest
            {
                Identity = SourceIdentity.Empty,
                RequiredColumns = selected.Select(c => new SourceColumnRef(c.ColumnName)).ToArray(),
                SourceRuntimeSettings = settings,
                OrderBy = []
            }, _path, true, 0).ExecutionPlan;
            var context = RuntimeV2TestContexts.CreateExecutionContext(
                allColumns: selected, sourceRuntimeSettings: settings, executionPlan: plan);
            Type[] types = [typeof(string), typeof(decimal?), typeof(int?), typeof(double?), typeof(long?)];
            _request = new QueryScopedRowSourceRequest(context, new QueryRowShape(selected.Select((c, i) =>
                new QueryRowField(i, i, c.ColumnName, types[i], true, c.ReadModifiers)).ToArray()));
            _verify = true;
            _ = Scan();
            _ = Deliver();
            _verify = false;
        }
        catch
        {
            Cleanup();
            throw;
        }
    }

    private void WriteInput()
    {
        using var output = new StreamWriter(_path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(Rows);
        output.WriteLine("Code,Balance,Units,Rate,Sequence");
        var wide = Shape == "wide";
        _expected = 0;
        for (var i = 0; i < Rows; i++)
        {
            var id = Shape == "distinct" ? i : i % 127;
            var code = Shape == "quoted" ? $"東京,\n{id}" : $"Łódź-{id}";
            var text = Shape == "quoted" ? $"\"{code}\"" : code;
            var balance = (i % 8191 - 4095) / (i % 2 == 0 ? 100m : 1000m);
            var units = i % 19;
            var rate = units / 4d;
            output.WriteLine(FormattableString.Invariant($"{text},{balance},{units},{rate},{i}"));
            _expected += StringComparer.Ordinal.GetHashCode(code) + (long)(balance * 1000m) + (wide ? units + (long)(rate * 4) + i : 0L);
        }
    }

    [GlobalCleanup]
    public void Cleanup() => File.Delete(_path);

    [Benchmark(Baseline = true)]
    public long Scan() => Execute<Empty>(0);

    [Benchmark]
    public long Deliver() => Shape == "wide" ? Execute<Wide>(_expected) : Execute<Narrow>(_expected);

    private long Execute<TMaterializer>(long expected) where TMaterializer : struct, IQueryRowMaterializer<Row>
    {
        var pipeline = new SeparatedValuesScanPipeline(
            new SeparatedValuesParallelBlockScanPipeline(ioDepth: Depth), forceParallel: true);
        var source = new SeparatedValuesQueryRowSource<Row, TMaterializer>(_path, ",", true, 0, _request, pipeline);
        var sink = new Consumer(Observe, _verify);
        if (!source.TryConsumePartitions(sink, Math.Max(2, Environment.ProcessorCount), CancellationToken.None)
            || sink.Count != Rows || (_verify && sink.Sum != expected))
            throw new InvalidOperationException($"Unexpected partition result {sink.Count}, {sink.Sum} vs {Rows}, {expected}.");
        Blocks = sink.Blocks;
        IdleTicks = sink.IdleTicks;
        return sink.Sum + sink.Count;
    }

    private readonly record struct Row(string? Code, decimal? Balance, int? Units, double? Rate, long? Sequence);

    private readonly struct Empty : IQueryRowMaterializer<Row>
    {
        public static Row Materialize<T>(scoped ref T reader) where T : IQuerySourceFieldReader, allows ref struct =>
            default;
    }

    private readonly struct Narrow : IQueryRowMaterializer<Row>
    {
        public static Row Materialize<T>(scoped ref T reader) where T : IQuerySourceFieldReader, allows ref struct =>
            new(reader.Read<string>(0), reader.Read<decimal?>(1), null, null, null);
    }

    private readonly struct Wide : IQueryRowMaterializer<Row>
    {
        public static Row Materialize<T>(scoped ref T reader) where T : IQuerySourceFieldReader, allows ref struct =>
            new(reader.Read<string>(0), reader.Read<decimal?>(1), reader.Read<int?>(2),
                reader.Read<double?>(3), reader.Read<long?>(4));
    }

    private sealed class Consumer(bool observe, bool verify) : IOrderedPartitionConsumer<Row>
    {
        private readonly object _gate = new();
        private int _outstanding;
        private long _emptySince;
        public long IdleTicks { get; private set; }
        public long Count { get; private set; }
        public long Sum { get; private set; }
        public int Blocks { get; private set; }

        public IRowPartition<Row> CreatePartition()
        {
            if (observe)
            {
                lock (_gate)
                {
                    if (_outstanding++ == 0 && _emptySince != 0)
                        IdleTicks += Stopwatch.GetTimestamp() - _emptySince;
                }
            }
            return new Partial(verify);
        }

        public bool TryCommit(IRowPartition<Row> partition)
        {
            var part = (Partial)partition;
            Count += part.Count;
            Sum += part.Sum;
            Blocks++;
            if (observe)
            {
                lock (_gate)
                {
                    if (--_outstanding == 0)
                        _emptySince = Stopwatch.GetTimestamp();
                }
            }
            return true;
        }

        public void ConsumeSerial(scoped in Row row) => throw new InvalidOperationException("Unexpected replay.");
    }

    private sealed class Partial(bool verify) : IStringKeyPartition<Row>
    {
        public bool AcceptsStringKeyHints => true;
        public long Count;
        public long Sum;
        public bool TryAdd(scoped in Row row) => TryAdd(in row, -1);

        public bool TryAdd(scoped in Row row, int stringKeyHint)
        {
            Count++;
            if (verify && row.Code is { } code)
                Sum += StringComparer.Ordinal.GetHashCode(code) + (long)(row.Balance!.Value * 1000m) + row.Units.GetValueOrDefault()
                    + (long)(row.Rate.GetValueOrDefault() * 4) + row.Sequence.GetValueOrDefault();
            return true;
        }
    }
}
