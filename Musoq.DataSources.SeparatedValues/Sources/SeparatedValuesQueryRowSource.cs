#nullable enable

using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.Schema.Optimization;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.Schema;
using Musoq.Schema.DataSources;

namespace Musoq.DataSources.SeparatedValues.Sources;

internal sealed class SeparatedValuesQueryRowSource<TRow, TMaterializer> : RowSourceBase<TRow>
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    private readonly SeparatedValuesScanRequest _request;
    private readonly QueryRowShape _shape;
    private readonly ISeparatedValuesQueryScanPipeline _scanPipeline;

    public SeparatedValuesQueryRowSource(
        string filePath,
        string separator,
        bool hasHeader,
        int skipLines,
        QueryScopedRowSourceRequest request,
        ISeparatedValuesQueryScanPipeline scanPipeline,
        SeparatedValuesDialect? dialect = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(separator);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scanPipeline);
        ArgumentOutOfRangeException.ThrowIfNegative(skipLines);
        if (separator.Length != 1 || separator[0] > 0x7f)
            throw new ArgumentException("The separator must be one ASCII character.", nameof(separator));

        _request = new SeparatedValuesScanRequest(
            Path.GetFullPath(filePath),
            separator,
            checked((byte)separator[0]),
            hasHeader,
            skipLines,
            request.ExecutionContext,
            dialect);
        _shape = request.Shape;
        _scanPipeline = scanPipeline;
    }

    public Int32ProbeFilter? Probe { get; set; }

    protected override void CollectChunks(IChunkWriter<TRow> writer)
    {
        _scanPipeline.Execute<TRow, TMaterializer>(_request with { Probe = Probe }, _shape, writer);
    }
}

// Core can request Chunks before the build index exists. Delay producer creation until MoveNext.
internal sealed class SeparatedValuesProbeSource<TRow, TMaterializer>(
    SeparatedValuesQueryRowSource<TRow, TMaterializer> rows, string column, CancellationToken token)
    : ProviderRowSource<TRow>(rows, SeparatedValuesSchema.Reports, token), IInt32ProbeFilterSource
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    private static readonly object Started = new();
    private object? _offer;

    internal bool HasOffer => _offer is Int32ProbeFilter;

    public bool TryAccept(Int32ProbeFilter filter) =>
        filter.ColumnName == column && Interlocked.CompareExchange(ref _offer, filter, null) is null;

    public override IEnumerable<IReadOnlyList<TRow>> Chunks
    {
        get
        {
            var offer = Interlocked.Exchange(ref _offer, Started);
            if (ReferenceEquals(offer, Started)) throw new InvalidOperationException("CSV probe sources are single use.");
            rows.Probe = offer as Int32ProbeFilter;
            try
            {
                foreach (var chunk in base.Chunks) yield return chunk;
            }
            finally { rows.Probe = null; }
        }
    }
}
