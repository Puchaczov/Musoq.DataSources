using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BenchmarkDotNet.Attributes;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.Structured;
using Musoq.Plugins;
using Musoq.Runtime;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Measurements;

[MemoryDiagnoser]
public class AggregationComponentBenchmarks
{
    private const int Rows = 65536;
    private const int PartitionSize = 128;
    private readonly decimal[] _values = new decimal[Rows];
    private readonly byte[][] _encoded = new byte[Rows][];
    private readonly byte[][] _labels = new byte[Rows][];
    private readonly string[] _keys = new string[Rows];
    private readonly StructuredStringPool _pool = new(1);
    private readonly Dictionary<ValueTuple<string>, int> _groups = [];
    private readonly AvgAggregateKernel<decimal>.State[] _partials = new AvgAggregateKernel<decimal>.State[Rows / PartitionSize];

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(169);
        var labels = Enumerable.Range(0, 512)
            .Select(i => Encoding.UTF8.GetBytes((i % 3 == 0 ? "Łódź/" : "Unit/") + i.ToString("D4", CultureInfo.InvariantCulture)))
            .ToArray();

        var expectedLength = 0;
        for (var i = 0; i < Rows; i++)
        {
            var value = new decimal(random.Next(1, 1_000_000), 0, 0, random.Next(2) == 0, (byte)(1 + i % 4));
            _values[i] = value;
            _encoded[i] = Encoding.UTF8.GetBytes(value.ToString(CultureInfo.InvariantCulture));
            if (!SeparatedValuesDecimalParser.TryParse(_encoded[i], out var parsed) || parsed != value)
                throw new InvalidOperationException("The generated amount did not round-trip.");

            var bytes = labels[random.Next(labels.Length)];
            _labels[i] = bytes;
            var key = _pool.GetOrAddUtf8(0, bytes);
            _keys[i] = key;
            _groups[ValueTuple.Create(key)] = key.Length;
            expectedLength += Encoding.UTF8.GetCharCount(bytes);
        }

        Array.Clear(_partials);
        for (var i = 0; i < Rows; i++)
            AvgAggregateKernel<decimal>.Set(ref _partials[i / PartitionSize], _values[i]);

        var expected = _values.Average();
        if (ParseAmounts() != _values.Sum() || Average() != expected || ExactPartialAverage() != expected ||
            MergeAverages() != expected || StringPoolHit() != expectedLength || FindGroup() != expectedLength ||
            _groups.Count != labels.Length || _pool.IsDisabled)
            throw new InvalidOperationException("Aggregation component verification failed.");
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public decimal ParseAmounts()
    {
        var sum = 0m;
        foreach (var bytes in _encoded)
        {
            if (!SeparatedValuesDecimalParser.TryParse(bytes, out var value))
                throw new FormatException();
            sum += value;
        }
        return sum;
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public int StringPoolHit()
    {
        var length = 0;
        foreach (var bytes in _labels)
            length += _pool.GetOrAddUtf8(0, bytes).Length;
        return length;
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public int FindGroup()
    {
        var length = 0;
        foreach (var key in _keys)
            length += CollectionsMarshal.GetValueRefOrAddDefault(_groups, ValueTuple.Create(key), out _);
        return length;
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public decimal? Average()
    {
        var state = new AvgAggregateKernel<decimal>.State();
        foreach (var value in _values)
            AvgAggregateKernel<decimal>.Set(ref state, value);
        return AvgAggregateKernel<decimal>.Get(in state);
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public decimal? ExactPartialAverage()
    {
        var bounds = new DecimalAggregationBounds();
        var state = new AvgAggregateKernel<decimal>.State();
        foreach (var value in _values)
        {
            if (!bounds.TryInclude(value))
                throw new InvalidOperationException("Unexpected replay for compact values.");
            AvgAggregateKernel<decimal>.Set(ref state, value);
        }
        return AvgAggregateKernel<decimal>.Get(in state);
    }

    [Benchmark(OperationsPerInvoke = Rows / PartitionSize)]
    public decimal? MergeAverages()
    {
        var state = new AvgAggregateKernel<decimal>.State();
        foreach (ref readonly var partial in _partials.AsSpan())
            AvgAggregateKernel<decimal>.Merge(ref state, in partial);
        return AvgAggregateKernel<decimal>.Get(in state);
    }
}
