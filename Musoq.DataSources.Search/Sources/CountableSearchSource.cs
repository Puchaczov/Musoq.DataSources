#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Execution;
using Musoq.DataSources.Search.Components.Many;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Components.Text;
using Musoq.DataSources.Search.Components.Traversal;
using Musoq.DataSources.Search.Entities;
using Musoq.Schema.DataSources;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Search.Sources;

internal enum SearchTotal { Lines, Occurrences, Files }

internal sealed class CountableSearchSource<T>(
    RowSource<T> source,
    SearchRequest request,
    SourceExecutionContext context,
    SearchTotal total)
{
    private readonly RowSource<T> _rows = SearchSchema.Reports.Wrap(source, context.EndWorkToken);

    internal IEnumerable<IReadOnlyList<T>> Chunks => _rows.Chunks;

    internal bool TryGetExactCount(CancellationToken token, out long count)
    {
        count = 0;
        var plan = context.Plan;
        // A per-file total cannot reproduce row filters, observably bounded matches,
        // or an early-exit regex file scan that may never reach a later invalid record.
        if (plan.AcceptedPredicate is not null || plan.AcceptedSkip.HasValue || plan.AcceptedTake.HasValue ||
            plan.AcceptedOrderBy.Count != 0 || plan.AcceptedComputedProjections.Count != 0 ||
            request.Context.IsEnabled || request.RecordMode != SearchRecordMode.PhysicalLine ||
            request.PartialPolicy != SearchPartialPolicy.Reject ||
            (request.PatternMode == SearchPatternMode.Literal && request.HasExplicitMaxRecordBytes) ||
            request.Limits.MaxMatchCount != SearchResourceLimits.Unlimited ||
            request.Limits.MaxInFlightOutputBytes != SearchResourceLimits.Unlimited ||
            SearchSharedTextPrefix.IsEnabled(context.SourceRuntimeSettings) ||
            total == SearchTotal.Files && request.PatternMode != SearchPatternMode.Literal)
            return false;

        token.ThrowIfCancellationRequested();
        SearchTestHooks.Measure("exactCounts");
        count = SearchSchema.Reports.Run(
            () => new SearchCountsSource(request, context).Reduce(total, token), token);
        return true;
    }
}

internal sealed class SearchTotalWriter(SearchTotal total, CancellationToken token) : IChunkWriter<SearchCount>
{
    public CancellationToken CancellationToken => token;
    internal long Count { get; private set; }

    // The coordinator may finish several files concurrently. Publish one
    // subtotal only after the complete file has passed source verification.
    private readonly Lock _gate = new();

    internal void CompleteFile(long occurrences, long lines)
    {
        token.ThrowIfCancellationRequested();
        var value = total switch
        {
            SearchTotal.Lines => lines,
            SearchTotal.Occurrences => occurrences,
            SearchTotal.Files => occurrences > 0 ? 1L : 0L,
            _ => throw new InvalidOperationException()
        };
        lock (_gate)
            Count = checked(Count + value);
    }

    public void Write(IReadOnlyList<SearchCount> rows) =>
        throw new InvalidOperationException("An exact count must not publish file rows.");
}
