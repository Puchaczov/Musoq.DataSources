using System;
using Musoq.DataSources.Common;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Musoq.DataSources.Structured;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.Json;

internal sealed class JsonPredicateEvaluator
{
    private static readonly JsonPredicateEvaluator Empty = new([], []);
    private readonly JsonPredicateTerm[] _terms;
    private readonly JsonPropertyLookup _lookup;
    private readonly int[][] _termsByProperty;
    private readonly bool[] _missing;

    private JsonPredicateEvaluator(JsonPredicateTerm[] terms, string[] outputs)
    {
        _terms = terms;
        // Narrow projections can collect slices during filtering. Wide rows keep
        // their separate projection pass so rejected rows avoid output bookkeeping.
        CollectsFields = outputs.Length is 1 or 2;
        var names = CollectsFields ? new List<string>(outputs) : new List<string>();
        var groups = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        _missing = new bool[terms.Length];
        for (var index = 0; index < terms.Length; index++)
        {
            var term = terms[index];
            _missing[index] = term.MatchesMissing;
            if (!groups.TryGetValue(term.Name, out var group))
            {
                groups.Add(term.Name, group = []);
                if (!names.Contains(term.Name))
                    names.Add(term.Name);
            }
            group.Add(index);
        }

        _lookup = new JsonPropertyLookup(names.ToArray());
        _termsByProperty = new int[names.Count][];
        for (var slot = 0; slot < names.Count; slot++)
            _termsByProperty[slot] = groups.TryGetValue(names[slot], out var group) ? group.ToArray() : [];
    }

    public bool CollectsFields { get; }

    public static JsonPredicateEvaluator Create(
        StructuredSchemaSnapshot snapshot,
        SourcePredicateExpression predicate,
        JsonRowLayout layout,
        string[] outputs,
        JsonStringReuse? reuse = null)
    {
        if (predicate is null)
            return Empty;

        var terms = new List<JsonPredicateTerm>();
        AddTerms(snapshot, predicate, layout, terms, reuse);
        return terms.Count == 0 ? Empty : new JsonPredicateEvaluator(terms.ToArray(), outputs);
    }

    public bool Matches(ReadOnlySpan<byte> record, JsonReaderOptions options, Span<JsonFieldSlice> fields)
    {
        if (_terms.Length == 0)
            return true;

        Span<bool> matched = _terms.Length <= 64
            ? stackalloc bool[_terms.Length]
            : new bool[_terms.Length];
        _missing.AsSpan().CopyTo(matched);
        fields.Clear();
        var reader = new Utf8JsonReader(record, true, new JsonReaderState(options));
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A framed JSON row must be an object.");

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("A JSON object must contain property names and values.");

            var slot = _lookup.Find(ref reader);
            if (!reader.Read())
                throw new JsonException("A JSON property has no value.");

            if (slot >= 0)
            {
                // Repeated properties replace both the predicate result and the slice.
                foreach (var index in _termsByProperty[slot])
                    matched[index] = _terms[index].Evaluate(ref reader);
            }

            var start = checked((int)reader.TokenStartIndex);
            var escaped = reader.ValueIsEscaped;
            if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
                reader.Skip();
            if ((uint)slot < (uint)fields.Length)
                fields[slot] = new JsonFieldSlice(start, checked((int)reader.BytesConsumed - start), escaped);
        }

        return !matched.Contains(false);
    }

    private static void AddTerms(
        StructuredSchemaSnapshot snapshot,
        SourcePredicateExpression predicate,
        JsonRowLayout layout,
        List<JsonPredicateTerm> terms, JsonStringReuse? reuse)
    {
        switch (predicate)
        {
            case SourcePredicateLogical { Operator: SourcePredicateLogicalOperator.And } logical:
                AddTerms(snapshot, logical.Left, layout, terms, reuse);
                AddTerms(snapshot, logical.Right, layout, terms, reuse);
                return;
            case SourcePredicatePatternMatch pattern:
                _ = layout.GetSlot(pattern.Column.Name);
                terms.Add(new JsonPatternPredicateTerm(pattern, reuse));
                return;
            case SourcePredicateComparison comparison when
                JsonSourcePlanner.TryGetComparisonParts(comparison, out var name, out var literal, out var op):
            {
                if (!snapshot.TryGetColumn(name, out var column))
                {
                    var dotIndex = name.LastIndexOf('.');
                    if (dotIndex < 0 || !snapshot.TryGetColumn(name[(dotIndex + 1)..], out column))
                        throw new StructuredUnknownColumnException(name, snapshot.Identity.CanonicalPath);
                    name = column.Name;
                }

                _ = layout.GetSlot(name);
                terms.Add(JsonPredicateTerm.Create(name, column.TypeState.Kind, literal.Value, op));
                return;
            }
            default:
                throw new InvalidOperationException("JSON execution received a predicate it did not accept.");
        }
    }
}

internal abstract class JsonPredicateTerm
{
    public string Name { get; }
    protected readonly SourcePredicateComparisonOperator Operator;

    protected JsonPredicateTerm(string name, SourcePredicateComparisonOperator op)
    {
        Name = name;
        Operator = op;
    }

    public static JsonPredicateTerm Create(string name, StructuredValueKind type, object literal,
        SourcePredicateComparisonOperator op) => type switch
    {
        StructuredValueKind.Long => new NumericTerm<long, LongReader>(name, op, Convert.ToInt64(literal, CultureInfo.InvariantCulture)),
        StructuredValueKind.Decimal => new NumericTerm<decimal, DecimalReader>(name, op, Convert.ToDecimal(literal, CultureInfo.InvariantCulture)),
        StructuredValueKind.Double => new NumericTerm<double, DoubleReader>(name, op, Convert.ToDouble(literal, CultureInfo.InvariantCulture)),
        StructuredValueKind.Boolean => new NumericTerm<bool, BooleanReader>(name, op, (bool)literal),
        StructuredValueKind.String => new StringTerm(name, op, (string)literal),
        _ => throw new InvalidOperationException($"JSON predicate type '{type}' is not supported.")
    };

    public virtual bool MatchesMissing => false;

    public abstract bool Evaluate(ref Utf8JsonReader reader);

    private interface IValueReader<T>
    {
        static abstract T Read(ref Utf8JsonReader reader);
    }

    private readonly struct LongReader : IValueReader<long>
    {
        public static long Read(ref Utf8JsonReader reader) => reader.GetInt64();
    }

    private readonly struct DecimalReader : IValueReader<decimal>
    {
        public static decimal Read(ref Utf8JsonReader reader) => reader.GetDecimal();
    }

    private readonly struct DoubleReader : IValueReader<double>
    {
        public static double Read(ref Utf8JsonReader reader) => reader.GetDouble();
    }

    private readonly struct BooleanReader : IValueReader<bool>
    {
        public static bool Read(ref Utf8JsonReader reader) => reader.GetBoolean();
    }

    private sealed class NumericTerm<T, TReader>(string name, SourcePredicateComparisonOperator op, T literal)
        : JsonPredicateTerm(name, op)
        where T : struct, IComparable<T>
        where TReader : struct, IValueReader<T>
    {
        public override bool Evaluate(ref Utf8JsonReader reader)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return false;
            var comparison = TReader.Read(ref reader).CompareTo(literal);
            return Operator switch
            {
                SourcePredicateComparisonOperator.Equal => comparison == 0,
                SourcePredicateComparisonOperator.NotEqual => comparison != 0,
                SourcePredicateComparisonOperator.GreaterThan => comparison > 0,
                SourcePredicateComparisonOperator.GreaterOrEqual => comparison >= 0,
                SourcePredicateComparisonOperator.LessThan => comparison < 0,
                SourcePredicateComparisonOperator.LessOrEqual => comparison <= 0,
                _ => false
            };
        }
    }

    private sealed class StringTerm : JsonPredicateTerm
    {
        private readonly byte[] _literalUtf8;
        internal StringTerm(string name, SourcePredicateComparisonOperator op, string literal) : base(name, op)
            => _literalUtf8 = Encoding.UTF8.GetBytes(literal);

        public override bool Evaluate(ref Utf8JsonReader reader)
            => reader.TokenType == JsonTokenType.String && (Operator == SourcePredicateComparisonOperator.Equal
                ? reader.ValueTextEquals(_literalUtf8)
                : !reader.ValueTextEquals(_literalUtf8));
    }
}

internal sealed class JsonPatternPredicateTerm : JsonPredicateTerm
{
    private readonly ProviderRegex.Matcher _regex;
    private readonly bool _negated;
    private readonly RecordStringCache? _reuse;
    private readonly int _reuseSlot;
    internal JsonPatternPredicateTerm(SourcePredicatePatternMatch match, JsonStringReuse? reuse)
        : base(match.Column.Name, SourcePredicateComparisonOperator.Equal)
    {
        _reuse = reuse?.Strings;
        _reuseSlot = reuse?.PredicateSlot(match.Column.Name) ?? -1;
        _regex = ProviderRegex.Prepare(match);
        _negated = match.IsNegated;
    }
    public override bool MatchesMissing => _negated;
    public override bool Evaluate(ref Utf8JsonReader reader)
    {
        string? value = null;
        if (reader.TokenType == JsonTokenType.String)
        {
            if (_reuse is null || !_reuse.TryRead(_reuseSlot, reader.TokenStartIndex, out value))
            {
                value = reader.GetString();
                if (_reuseSlot >= 0) _reuse!.StoreDecoded(_reuseSlot, reader.TokenStartIndex, value!);
            }
        }
        return ProviderRegex.Evaluate(_regex, _negated, value) == true;
    }
}
