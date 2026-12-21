#nullable enable

using System;
using System.Collections.Generic;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.System;

internal static class SystemSourcePlanner
{
    public static SourcePlanResult Plan(string name, SourcePlanRequest request, object[] arguments)
    {
        if (!name.Equals("range", StringComparison.OrdinalIgnoreCase))
            return SourcePlanResult.RejectAll(request);

        var (acceptedPredicate, residualPredicate) = SplitPredicate(request.Predicate, IsSupportedPredicate);
        var (acceptedOrderBy, residualOrderBy) = SplitNaturalAscendingOrder(request.OrderBy, nameof(RangeItemEntity.Value));
        var acceptsSlice = residualPredicate is null && residualOrderBy.Count == 0;

        return new SourcePlanResult
        {
            GuaranteedOrder = [new(new(nameof(RangeItemEntity.Value)), OrderDirection.Ascending)],
            GuaranteedOrderIsUnique = true,
            ExecutionPlan = new SourceExecutionPlan
            {
                Identity = request.Identity,
                AcceptedColumns = [],
                AcceptedPredicate = acceptedPredicate,
                AcceptedOrderBy = acceptedOrderBy,
                AcceptedSkip = acceptsSlice ? request.Skip : null,
                AcceptedTake = acceptsSlice ? request.Take : null,
                Properties = new Dictionary<string, object?>()
            },
            AcceptedColumns = [],
            AcceptedPredicate = acceptedPredicate,
            ResidualPredicate = residualPredicate,
            AcceptedOrderBy = acceptedOrderBy,
            ResidualOrderBy = residualOrderBy,
            AcceptedSkip = acceptsSlice ? request.Skip : null,
            ResidualSkip = acceptsSlice ? null : request.Skip,
            AcceptedTake = acceptsSlice ? request.Take : null,
            ResidualTake = acceptsSlice ? null : request.Take,
            Cardinality = Count(arguments, acceptedPredicate, acceptsSlice ? request.Skip : null,
                acceptsSlice ? request.Take : null),
            Diagnostics = [],
            ContractDiagnostics = []
        };
    }

    internal static bool TryBounds(object[] arguments, out long start, out long end)
    {
        start = end = 0;
        if (arguments.Length is not (1 or 2) ||
            !Array.TrueForAll(arguments, static value => value is long or int or uint or short or ushort or byte or sbyte or char))
            return false;
        if (arguments.Length == 2) start = Convert.ToInt64(arguments[0]);
        end = Convert.ToInt64(arguments[^1]);
        return true;
    }

    private static CardinalityEstimate Count(object[] arguments, SourcePredicateExpression? predicate,
        long? skip, long? take)
    {
        if (take == 0) return CardinalityEstimate.Exact(0);
        if (!TryBounds(arguments, out var first, out var end))
            return take is > 0
                ? CardinalityEstimate.Bounded(0, take, 1, "Accepted TAKE limits the source.")
                : CardinalityEstimate.Unknown("Unresolved range bounds.");

        var excluded = Restrict(predicate, ref first, ref end);
        var count = Int128.Max(0, (Int128)end - first);
        if (excluded != null)
            foreach (var value in excluded)
                if (value >= first && value < end) count--;
        count = Int128.Max(0, count - Math.Max(0L, skip.GetValueOrDefault()));
        if (take.HasValue) count = Int128.Min(count, Math.Max(0L, take.Value));
        return count <= long.MaxValue
            ? CardinalityEstimate.Exact((long)count)
            : CardinalityEstimate.Unknown("The emitted range exceeds Int64.");
    }

    internal static HashSet<long>? Restrict(SourcePredicateExpression? predicate, ref long first, ref long end)
    {
        HashSet<long>? excluded = null;
        Restrict(predicate, ref first, ref end, ref excluded);
        return excluded;
    }

    // Both planning and execution use an exclusive upper bound, even at long.MaxValue.
    private static void Restrict(SourcePredicateExpression? predicate, ref long first, ref long end,
        ref HashSet<long>? excluded)
    {
        if (predicate is null) return;
        if (predicate is SourcePredicateLogical { Operator: SourcePredicateLogicalOperator.And } and)
        {
            Restrict(and.Left, ref first, ref end, ref excluded);
            Restrict(and.Right, ref first, ref end, ref excluded);
            return;
        }

        if (predicate is not SourcePredicateComparison comparison ||
            !TryGetComparisonParts(comparison, out _, out var literal, out var op) ||
            !TryGetInt64(literal.Value, out var value))
            throw new InvalidOperationException("Unexpected accepted range predicate.");

        var next = value == long.MaxValue ? value : value + 1;
        switch (op)
        {
            case SourcePredicateComparisonOperator.Equal:
                first = Math.Max(first, value);
                end = Math.Min(end, next);
                break;
            case SourcePredicateComparisonOperator.NotEqual:
                (excluded ??= []).Add(value);
                break;
            case SourcePredicateComparisonOperator.GreaterThan: first = Math.Max(first, next); break;
            case SourcePredicateComparisonOperator.GreaterOrEqual: first = Math.Max(first, value); break;
            case SourcePredicateComparisonOperator.LessThan: end = Math.Min(end, value); break;
            case SourcePredicateComparisonOperator.LessOrEqual: end = Math.Min(end, next); break;
            default: throw new InvalidOperationException("Unsupported range comparison.");
        }
    }

    private static bool IsSupportedPredicate(SourcePredicateExpression expression)
    {
        return expression is SourcePredicateComparison comparison &&
               TryGetComparisonParts(comparison, out var columnName, out var literal, out _) &&
               columnName.Equals(nameof(RangeItemEntity.Value), StringComparison.OrdinalIgnoreCase) &&
               TryGetInt64(literal.Value, out _);
    }

    private static (IReadOnlyList<OrderByExpression> Accepted, IReadOnlyList<OrderByExpression> Residual)
        SplitNaturalAscendingOrder(IReadOnlyList<OrderByExpression>? orderBy, string columnName)
    {
        if (orderBy is null || orderBy.Count == 0)
            return ([], []);

        if (orderBy.Count == 1 &&
            NormalizeColumnName(orderBy[0].Column.Name).Equals(columnName, StringComparison.OrdinalIgnoreCase) &&
            orderBy[0].Direction == OrderDirection.Ascending)
            return (orderBy, []);

        return ([], orderBy);
    }

    private static (SourcePredicateExpression? Accepted, SourcePredicateExpression? Residual) SplitPredicate(
        SourcePredicateExpression? predicate,
        Func<SourcePredicateExpression, bool> canAccept)
    {
        if (predicate is null)
            return (null, null);

        if (predicate is SourcePredicateLogical { Operator: SourcePredicateLogicalOperator.And } logical)
        {
            var left = SplitPredicate(logical.Left, canAccept);
            var right = SplitPredicate(logical.Right, canAccept);

            return (CombineAnd(left.Accepted, right.Accepted), CombineAnd(left.Residual, right.Residual));
        }

        return canAccept(predicate) ? (predicate, null) : (null, predicate);
    }

    private static SourcePredicateExpression? CombineAnd(SourcePredicateExpression? left, SourcePredicateExpression? right)
    {
        return (left, right) switch
        {
            (null, null) => null,
            (not null, null) => left,
            (null, not null) => right,
            _ => new SourcePredicateLogical(SourcePredicateLogicalOperator.And, left, right)
        };
    }

    private static bool TryGetComparisonParts(
        SourcePredicateComparison comparison,
        out string columnName,
        out SourcePredicateLiteral literal,
        out SourcePredicateComparisonOperator op)
    {
        if (comparison.Left is SourcePredicateColumn leftColumn &&
            comparison.Right is SourcePredicateLiteral rightLiteral)
        {
            columnName = NormalizeColumnName(leftColumn.Column.Name);
            literal = rightLiteral;
            op = comparison.Operator;
            return true;
        }

        if (comparison.Right is SourcePredicateColumn rightColumn &&
            comparison.Left is SourcePredicateLiteral leftLiteral)
        {
            columnName = NormalizeColumnName(rightColumn.Column.Name);
            literal = leftLiteral;
            op = Invert(comparison.Operator);
            return true;
        }

        columnName = string.Empty;
        literal = null!;
        op = comparison.Operator;
        return false;
    }

    private static SourcePredicateComparisonOperator Invert(SourcePredicateComparisonOperator op)
    {
        return op switch
        {
            SourcePredicateComparisonOperator.GreaterThan => SourcePredicateComparisonOperator.LessThan,
            SourcePredicateComparisonOperator.GreaterOrEqual => SourcePredicateComparisonOperator.LessOrEqual,
            SourcePredicateComparisonOperator.LessThan => SourcePredicateComparisonOperator.GreaterThan,
            SourcePredicateComparisonOperator.LessOrEqual => SourcePredicateComparisonOperator.GreaterOrEqual,
            _ => op
        };
    }

    private static string NormalizeColumnName(string name)
    {
        var dotIndex = name.LastIndexOf('.');
        return dotIndex >= 0 ? name[(dotIndex + 1)..] : name;
    }

    private static bool TryGetInt64(object? value, out long number)
    {
        switch (value)
        {
            case byte or sbyte or short or ushort or int or uint or long:
                number = Convert.ToInt64(value);
                return true;
            default:
                number = default;
                return false;
        }
    }
}
