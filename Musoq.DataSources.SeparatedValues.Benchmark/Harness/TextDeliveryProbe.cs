using System.Diagnostics;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.Schema;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Benchmark.Harness;

// Instrument only the chunk interface. The full probe measures the unmodified provider separately.
internal sealed class TextDeliveryProbe : ISeparatedValuesQueryScanPipeline
{
    private long _start;
    private long _producer;
    private long _finish;
    private long _end;
    private long _publication;
    private long _advance;
    private int _chunks;

    public ISchemaProvider CreateProvider() => new Schema(this);

    public void Begin()
    {
        _producer = _finish = _end = _publication = _advance = 0;
        _chunks = 0;
        _start = Stopwatch.GetTimestamp();
    }

    public object Report()
    {
        if (_producer == 0 || _finish == 0 || _end == 0)
            throw new InvalidOperationException("The selected query did not drain the observed chunk source.");
        return new
        {
            chunks = _chunks,
            startupUs = Micros(_producer - _start),
            producerUs = Micros(_finish - _producer),
            publicationUs = Micros(_publication),
            advanceUs = Micros(_advance),
            drainUs = Micros(_end - _finish)
        };
    }

    private static double Micros(long ticks) => ticks * 1_000_000d / Stopwatch.Frequency;

    public void Execute<TRow, TMaterializer>(SeparatedValuesScanRequest request, QueryRowShape shape,
        IChunkWriter<TRow> writer) where TMaterializer : struct, IQueryRowMaterializer<TRow>
    {
        _producer = Stopwatch.GetTimestamp();
        try
        {
            SeparatedValuesPipelineModules.Default.ScanPipeline.Execute<TRow, TMaterializer>(
                request, shape, new Writer<TRow>(writer, this));
        }
        finally
        {
            _finish = Stopwatch.GetTimestamp();
        }
    }

    private sealed class Writer<T>(IChunkWriter<T> inner, TextDeliveryProbe probe) : IChunkWriter<T>
    {
        public CancellationToken CancellationToken => inner.CancellationToken;

        public void Write(IReadOnlyList<T> rows)
        {
            var start = Stopwatch.GetTimestamp();
            inner.Write(rows);
            probe._publication += Stopwatch.GetTimestamp() - start;
            probe._chunks++;
        }
    }

    private sealed class Schema(TextDeliveryProbe probe) : SeparatedValuesSchema(
        new SeparatedValuesPipelineModules(SeparatedValuesPipelineModules.Default.SchemaResolver, probe)),
        ISchemaProvider, IQueryScopedRowSourceSchema
    {
        public ISchema GetSchema(string name) => this;

        public new RowSource<T> GetQueryScopedRowSource<T, TM, TA>(
            string name, QueryScopedRowSourceRequest request, TA parameters)
            where TM : struct, IQueryRowMaterializer<T>
            where TA : struct, ISourceArguments =>
            new Observed<T>(base.GetQueryScopedRowSource<T, TM, TA>(name, request, parameters), probe);
    }

    private sealed class Observed<T>(RowSource<T> inner, TextDeliveryProbe probe) : RowSource<T>
    {
        public override IEnumerable<IReadOnlyList<T>> Chunks
        {
            get
            {
                using (var chunks = inner.Chunks.GetEnumerator())
                {
                    while (true)
                    {
                        var start = Stopwatch.GetTimestamp();
                        var available = chunks.MoveNext();
                        probe._advance += Stopwatch.GetTimestamp() - start;
                        if (!available)
                            break;
                        yield return chunks.Current;
                    }
                }
                probe._end = Stopwatch.GetTimestamp();
            }
        }
    }
}
