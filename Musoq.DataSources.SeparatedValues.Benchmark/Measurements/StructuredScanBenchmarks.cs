using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Musoq.DataSources.SeparatedValues.Components.Execution;
using Musoq.DataSources.Structured;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Measurements;

public enum KeyDistribution
{
    Sequential,
    Shuffled,
    Skewed,
    Unique
}

[MemoryDiagnoser]
public class StructuredScanKeyBenchmarks
{
    private const int Rows = 65536;
    private readonly byte[][] _keys = new byte[Rows][];

    [ParamsAllValues]
    public KeyDistribution Distribution { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(710);
        var expected = 0;
        var check = new StructuredStringPool(1);
        for (var i = 0; i < Rows; i++)
        {
            var id = Distribution switch
            {
                KeyDistribution.Sequential => i % 8192,
                KeyDistribution.Shuffled => random.Next(8192),
                KeyDistribution.Skewed => i % 10 == 0 ? i : random.Next(32),
                KeyDistribution.Unique => i,
                _ => throw new ArgumentOutOfRangeException()
            };
            var key = (id % 3 == 0 ? "Łódź/製品/" : "Unit/") + id.ToString(CultureInfo.InvariantCulture);
            _keys[i] = Encoding.UTF8.GetBytes(key);
            if (check.GetOrAddUtf8(0, _keys[i]) != key)
                throw new InvalidOperationException("The pool returned a different key.");
            expected += key.Length;
        }

        if (Lookup() != expected)
            throw new InvalidOperationException("The key lengths do not match.");
    }

    // Include growth and saturation once per scan, even after warmup.
    [Benchmark(OperationsPerInvoke = Rows)]
    public int Lookup()
    {
        var pool = new StructuredStringPool(1);
        var length = 0;
        foreach (var key in _keys)
            length += pool.GetOrAddUtf8(0, key).Length;
        return length;
    }
}

[MemoryDiagnoser]
public class StructuredScanFieldBenchmarks
{
    private const int Rows = 4096;
    private readonly byte[][] _records = new byte[Rows][];
    private readonly StructuredStringPool _pool = new(3);
    private SeparatedValuesPhysicalFieldTraversal _fields = null!;

    [GlobalSetup]
    public void Setup()
    {
        _fields = new SeparatedValuesPhysicalFieldTraversal([0, 1, 2], _pool, CultureInfo.InvariantCulture);
        var expected = 0m;
        var lengths = 0;
        for (var i = 0; i < Rows; i++)
        {
            var value = (i - Rows / 2) / 100m;
            var text = value.ToString(CultureInfo.InvariantCulture);
            _records[i] = Encoding.UTF8.GetBytes($"S{i % 128},{text},倉庫");
            expected += value;
            lengths += text.Length;
        }

        if (Capture() != lengths || CaptureValidated() != lengths || ReadAmounts() != expected)
            throw new InvalidOperationException("Unexpected field offsets or amounts.");
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public int Capture()
    {
        var length = 0;
        foreach (var row in _records)
        {
            _fields.CaptureUnquotedProjection(row, (byte)',');
            length += _fields.GetLocation(1).Length;
        }

        return length;
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public int CaptureValidated()
    {
        var length = 0;
        foreach (var row in _records)
        {
            _fields.CaptureValidatedProjection(row, (byte)',');
            length += _fields.GetLocation(1).Length;
        }

        return length;
    }

    [Benchmark(OperationsPerInvoke = Rows)]
    public decimal ReadAmounts()
    {
        var total = 0m;
        foreach (var row in _records)
        {
            _fields.CaptureUnquotedProjection(row, (byte)',');
            total += SeparatedValuesTypedValueReader.Read<decimal>(
                row, in _fields.GetLocation(1), 1, CultureInfo.InvariantCulture, _pool);
        }

        return total;
    }
}
