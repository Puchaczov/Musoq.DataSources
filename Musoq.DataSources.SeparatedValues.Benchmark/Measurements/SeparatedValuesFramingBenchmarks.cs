using System.Buffers;
using System.Text;
using BenchmarkDotNet.Attributes;
using Musoq.DataSources.SeparatedValues.Components.Execution;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Measurements;

[MemoryDiagnoser]
public class SeparatedValuesFramingBenchmarks
{
    private readonly QuoteParitySeparatedValuesRecordBoundaryAnalyzer _analyzer = new();
    private SeparatedValuesByteBlock _block = null!;
    private SeparatedValuesFramingAnalysisOptions _options;

    [Params(2, 5, 16)]
    public int Columns { get; set; }

    [Params(false, true)]
    public bool CrLf { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var row = Encoding.UTF8.GetBytes(string.Join(',', Enumerable.Range(0, Columns)
            .Select(i => i % 2 == 0 ? "éclair" : "-8.375")) + (CrLf ? "\r\n" : "\n"));
        var length = SeparatedValuesParallelBlockScanPipeline.DefaultBlockSize;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        for (var i = 0; i < length; i += row.Length)
            row.AsSpan(0, Math.Min(row.Length, length - i)).CopyTo(buffer.AsSpan(i));
        _block = new SeparatedValuesByteBlock(0, 0, buffer, length);
        _options = new SeparatedValuesFramingAnalysisOptions((byte)',', Columns);
        if (Frame() != length / row.Length - 1)
            throw new InvalidOperationException("Incorrect complete tail row count.");
    }

    [Benchmark]
    public long Frame()
    {
        using var analysis = _analyzer.AnalyzeFraming(_block, _options);
        if (analysis.ValidationError != SeparatedValuesCompactValidationError.None)
            throw new InvalidOperationException("Unexpected framing error.");
        return analysis.TailRowCount;
    }

    [GlobalCleanup]
    public void Cleanup() => _block.Dispose();
}
