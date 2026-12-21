#nullable enable

using System;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Structured;

internal static class StructuredCardinality
{
    // This is the output of the scan. Core still applies any residual filter or page.
    internal static CardinalityEstimate Estimate(long? rows, bool filtered, long? skip, long? take)
    {
        if (take == 0) return CardinalityEstimate.Exact(0);
        if (!rows.HasValue)
            return take is > 0
                ? CardinalityEstimate.Bounded(0, take, 1, "Only the accepted TAKE bounds the scan.")
                : CardinalityEstimate.Unknown("No complete current discovery count.");

        var maximum = Math.Max(0, rows.Value - Math.Max(0, skip.GetValueOrDefault()));
        if (take is > 0) maximum = Math.Min(maximum, take.Value);
        return filtered && maximum > 0
            ? CardinalityEstimate.Bounded(0, maximum, 1, "Filtering can reduce the discovered page.")
            : CardinalityEstimate.Exact(maximum, "Complete discovery after accepted paging.");
    }
}
