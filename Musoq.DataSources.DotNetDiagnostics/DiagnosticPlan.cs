using Musoq.DataSources.Common;
using Musoq.DataSources.DotNetDiagnostics.Reader;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.DotNetDiagnostics;

internal static class DiagnosticPlan
{
    private static string Simple(string name) => name.Split('.').Last();

    private static System.Reflection.PropertyInfo? Field(Relation relation, string name) =>
        relation.Fields.FirstOrDefault(f =>
            f.Name.Equals(Simple(name), StringComparison.OrdinalIgnoreCase)
        );

    private static bool Integral(Type t) => t == typeof(long) || t == typeof(int);

    private static bool NumericPair(
        Relation relation,
        SourcePredicateExpression left,
        SourcePredicateExpression right
    ) =>
        left is SourcePredicateColumn c
        && right is SourcePredicateLiteral { Value: int or long }
        && Field(relation, c.Column.Name) is { } f
        && Integral(f.PropertyType);

    private static bool Supported(Relation relation, SourcePredicateExpression expression) =>
        expression switch
        {
            SourcePredicatePatternMatch match => Field(relation, match.Column.Name)?.PropertyType
                == typeof(string)
                && ProviderRegex.IsSupportedPattern(match),
            SourcePredicateComparison
            {
                Operator: SourcePredicateComparisonOperator.Equal,
                Left: SourcePredicateColumn c,
                Right: SourcePredicateLiteral { Value: string }
            } => Field(relation, c.Column.Name)?.PropertyType == typeof(string),
            SourcePredicateLogical l => Enum.IsDefined(l.Operator)
                && Supported(relation, l.Left)
                && Supported(relation, l.Right),
            SourcePredicateNullCheck { Expression: SourcePredicateColumn c } => Field(
                relation,
                c.Column.Name
            ) != null,
            SourcePredicateIn
            {
                Expression: SourcePredicateColumn c,
                Values.Count: > 0 and <= 128
            } list => Field(relation, c.Column.Name) is { } f
                && Integral(f.PropertyType)
                && list.Values.All(v => v is SourcePredicateLiteral { Value: int or long }),
            SourcePredicateComparison cmp when Enum.IsDefined(cmp.Operator) => NumericPair(
                relation,
                cmp.Left,
                cmp.Right
            ) || NumericPair(relation, cmp.Right, cmp.Left),
            _ => false,
        };

    private static SourcePredicateExpression? And(
        SourcePredicateExpression? left,
        SourcePredicateExpression? right
    ) =>
        left == null ? right
        : right == null ? left
        : new SourcePredicateLogical(SourcePredicateLogicalOperator.And, left, right);

    private static (SourcePredicateExpression? Accepted, SourcePredicateExpression? Residual) Split(
        Relation relation,
        SourcePredicateExpression? predicate
    )
    {
        if (
            predicate is SourcePredicateLogical
            {
                Operator: SourcePredicateLogicalOperator.And
            } both
        )
        {
            var left = Split(relation, both.Left);
            var right = Split(relation, both.Right);
            return (And(left.Accepted, right.Accepted), And(left.Residual, right.Residual));
        }
        return predicate != null && Supported(relation, predicate)
            ? (predicate, null)
            : (null, predicate);
    }

    internal static SourcePlanResult Plan(Relation relation, SourcePlanRequest request)
    {
        var result = SourcePlanResult.RejectAll(request);
        request.CancellationToken.ThrowIfCancellationRequested();
        var (predicate, residual) = Split(relation, request.Predicate);
        var columns = request.RequiredColumns;
        if (
            columns.Any(c =>
                !relation.Fields.Any(f =>
                    f.Name.Equals(Simple(c.Name), StringComparison.OrdinalIgnoreCase)
                )
            )
        )
            columns = [];
        var ordered =
            relation.Name != "retentionPath"
            && request.OrderBy.All(o =>
                Enum.IsDefined(o.Direction)
                && Field(relation, o.Column.Name) is { } f
                && Integral(f.PropertyType)
            );
        var order = ordered ? request.OrderBy : [];
        var slice =
            ordered
            && residual == null
            && request.Skip is not < 0
            && request.Take is not < 0
            && request.RequestedComputedProjections.Count == 0;
        return result with
        {
            // The recursive lookup always orders by these two integer fields. A malformed
            // capture may contain ties, so do not claim a unique path key.
            GuaranteedOrder = relation.Name == "retentionPath" &&
                (columns.Count == 0 || new[] { "RuntimeId", "Depth" }.All(key =>
                    columns.Any(column => Simple(column.Name).Equals(key, StringComparison.OrdinalIgnoreCase))))
                ? [new(new("RuntimeId"), OrderDirection.Ascending), new(new("Depth"), OrderDirection.Ascending)]
                : [],
            AcceptedColumns = columns,
            AcceptedOrderBy = order,
            AcceptedSkip = slice ? request.Skip : null,
            AcceptedTake = slice ? request.Take : null,
            AcceptedPredicate = predicate,
            ResidualPredicate = residual,
            ResidualOrderBy = ordered ? [] : request.OrderBy,
            ResidualSkip = slice ? null : request.Skip,
            ResidualTake = slice ? null : request.Take,
            Cardinality = CardinalityEstimate.Unknown(
                "Diagnostic row counts depend on the offline artifact."
            ),
            Diagnostics =
            [
                OptimizationDiagnostic.Info(
                    $"Diagnostic scan of {relation.Name} projects {(columns.Count == 0 ? relation.Fields.Length : columns.Count)} columns. Source filter {predicate != null}. Residual filter {residual != null}."
                ),
            ],
            ExecutionPlan = result.ExecutionPlan with
            {
                AcceptedColumns = columns,
                AcceptedOrderBy = order,
                AcceptedSkip = slice ? request.Skip : null,
                AcceptedTake = slice ? request.Take : null,
                AcceptedPredicate = predicate,
                PredicateApplications = SourcePredicateApplication.ForRowFiltering(predicate),
            },
        };
    }

    internal static ReadOptions Options(
        Relation relation,
        SourceExecutionPlan plan,
        Selection? selection
    )
    {
        var patterns = new List<Func<string?, bool>>();
        var values = new List<FilterValue>();

        string Bind(FilterValue value)
        {
            values.Add(value);
            return "@p" + values.Count;
        }
        string Render(SourcePredicateExpression predicate)
        {
            switch (predicate)
            {
                case SourcePredicateLogical logical:
                    var op = logical.Operator == SourcePredicateLogicalOperator.And ? "AND" : "OR";
                    return $"({Render(logical.Left)} {op} {Render(logical.Right)})";
                case SourcePredicateNullCheck check:
                    return $"{Render(check.Expression)} IS {(check.IsNegated ? "NOT " : "")}NULL";
                case SourcePredicateIn list:
                    return $"{Render(list.Expression)} {(list.IsNegated ? "NOT " : "")}IN ({string.Join(",", list.Values.Select(Render))})";
                case SourcePredicatePatternMatch match:
                    var matcher = ProviderRegex.Prepare(match);
                    patterns.Add(value =>
                        ProviderRegex.Evaluate(matcher, match.IsNegated, value) == true
                    );
                    return $"matches{patterns.Count}([{Field(relation, match.Column.Name)!.Name}])";
                case SourcePredicateLiteral { Value: string text }:
                    return Bind(new FilterValue(0, text));
                case SourcePredicateLiteral literal:
                    return Bind(new FilterValue(Convert.ToInt64(literal.Value)));
                case SourcePredicateColumn c:
                    return $"[{Field(relation, c.Column.Name)!.Name}]";
                case SourcePredicateComparison comparison:
                    var symbol = comparison.Operator switch
                    {
                        SourcePredicateComparisonOperator.Equal => "=",
                        SourcePredicateComparisonOperator.NotEqual => "<>",
                        SourcePredicateComparisonOperator.GreaterThan => ">",
                        SourcePredicateComparisonOperator.LessThan => "<",
                        SourcePredicateComparisonOperator.GreaterOrEqual => ">=",
                        SourcePredicateComparisonOperator.LessOrEqual => "<=",
                        _ => throw new InvalidOperationException(),
                    };

                    return $"{Render(comparison.Left)}{symbol}{Render(comparison.Right)}";
                default:
                    throw new InvalidOperationException("Unsupported diagnostic predicate.");
            }
        }
        var sql = plan.AcceptedPredicate == null ? null : Render(plan.AcceptedPredicate);
        return new(selection, plan.AcceptedColumns.Select(c => Simple(c.Name)).ToArray())
        {
            Order = plan
                .AcceptedOrderBy.Select(o =>
                    (Field(relation, o.Column.Name)!.Name, o.Direction == OrderDirection.Descending)
                )
                .ToArray(),
            Skip = plan.AcceptedSkip,
            Take = plan.AcceptedTake,
            Where = sql,
            Parameters = values,
            Patterns = patterns,
        };
    }
}
