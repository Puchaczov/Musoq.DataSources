#nullable enable

using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.Schema.Optimization;
using Musoq.DataSources.SeparatedValues.Components.Contracts;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.SeparatedValues.Components.Execution;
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

    internal bool TryGetExactCount(CancellationToken token, out long count)
    {
        count = 0;
        return Probe is null && _scanPipeline is SeparatedValuesScanPipeline pipeline &&
               pipeline.TryGetExactCount<TRow, TMaterializer>(_request, _shape, token, out count);
    }

    internal bool TryConsumePartitions(
        IOrderedPartitionConsumer<TRow> consumer, int maximumParallelism, CancellationToken token)
    {
        return Probe is null && _scanPipeline is SeparatedValuesScanPipeline pipeline &&
               pipeline.TryConsumePartitions<TRow, TMaterializer>(_request, _shape, consumer, maximumParallelism, token);
    }

    protected override void CollectChunks(IChunkWriter<TRow> writer)
    {
        _scanPipeline.Execute<TRow, TMaterializer>(_request with { Probe = Probe }, _shape, writer);
    }
}

internal class SeparatedValuesPartitionSource<TRow, TMaterializer>(
    SeparatedValuesQueryRowSource<TRow, TMaterializer> rows, CancellationToken token)
    : ProviderRowSource<TRow>(rows, SeparatedValuesSchema.Reports, token), IPartitionedRowSource<TRow>, IExactCountSource
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    protected SeparatedValuesQueryRowSource<TRow, TMaterializer> Rows { get; } = rows;

    public bool TryGetExactCount(CancellationToken token, out long count)
    {
        // A probe can receive a runtime filter after the source has been created.
        if (this is IInt32ProbeFilterSource)
        {
            count = 0;
            return false;
        }

        long result = 0;
        var accepted = Diagnostics.Run(() => Rows.TryGetExactCount(token, out result), QueryToken);
        count = result;
        return accepted;
    }

    public virtual bool TryConsumePartitions(
        IOrderedPartitionConsumer<TRow> consumer, int maximumParallelism, CancellationToken cancellationToken)
    {
        return Diagnostics.Run(
            () => Rows.TryConsumePartitions(consumer, maximumParallelism, cancellationToken), QueryToken);
    }
}

// Core can request Chunks before the build index exists. Delay producer creation until MoveNext.
internal sealed class SeparatedValuesProbeSource<TRow, TMaterializer>(
    SeparatedValuesQueryRowSource<TRow, TMaterializer> rows, string column, CancellationToken token)
    : SeparatedValuesPartitionSource<TRow, TMaterializer>(rows, token), IInt32ProbeFilterSource
    where TMaterializer : struct, IQueryRowMaterializer<TRow>
{
    private static readonly object Started = new();
    private object? _offer;

    internal bool HasOffer => _offer is Int32ProbeFilter;

    public bool TryAccept(Int32ProbeFilter filter) =>
        filter.ColumnName == column && Interlocked.CompareExchange(ref _offer, filter, null) is null;

    public override bool TryConsumePartitions(
        IOrderedPartitionConsumer<TRow> consumer, int maximumParallelism, CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _offer, Started, null) is not null)
            return false;
        if (base.TryConsumePartitions(consumer, maximumParallelism, cancellationToken))
            return true;
        Interlocked.Exchange(ref _offer, null);
        return false;
    }

    public override IEnumerable<IReadOnlyList<TRow>> Chunks
    {
        get
        {
            var offer = Interlocked.Exchange(ref _offer, Started);
            if (ReferenceEquals(offer, Started)) throw new InvalidOperationException("CSV probe sources are single use.");
            Rows.Probe = offer as Int32ProbeFilter;
            try
            {
                foreach (var chunk in base.Chunks) yield return chunk;
            }
            finally { Rows.Probe = null; }
        }
    }
}
