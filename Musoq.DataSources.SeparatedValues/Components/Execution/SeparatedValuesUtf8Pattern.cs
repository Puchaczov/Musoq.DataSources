#nullable enable

using System;
using System.Globalization;
using System.Text;
using Musoq.DataSources.Common;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.Structured;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Components.Execution;

/// <summary>A bound string predicate, shared by ordinary and indexed CSV records.</summary>
internal sealed class SeparatedValuesUtf8Pattern
{
    private const int MaxStackInputLength = 256;
    private readonly ProviderRegex.Matcher _matcher;
    private readonly SourcePredicateStringMatch? _asciiLike;
    private readonly bool _hasI;

    internal SeparatedValuesUtf8Pattern(SourcePredicatePatternMatch pattern)
    {
        _matcher = ProviderRegex.Prepare(pattern);
        IsNegated = pattern.IsNegated;
        if (pattern is SourcePredicateStringMatch like && Ascii.IsValid(like.Needle))
        {
            _asciiLike = like;
            _hasI = like.Needle.AsSpan().ContainsAny('i', 'I');
        }
    }

    internal bool IsNegated { get; }

    internal bool Matches(SeparatedValuesUtf8Field field, RecordStringCache? cache, int slot, bool indexed = false)
    {
        if (SeparatedValuesValueConverter.IsNull(field))
            return IsNegated;

        if (!field.NeedsUnescaping)
        {
            var bytes = field.EncodedValue;
            if (_asciiLike is not null && MatchesLiteral(bytes, _asciiLike) is { } matched)
                return matched != IsNegated;

            // Indexed projection can look up the original bytes in the string pool.
            // Avoid allocating a string before we know the row will be emitted.
            if ((indexed || _asciiLike is not null || slot < 0) && bytes.Length <= MaxStackInputLength)
                return MatchShortField(bytes) != IsNegated;
        }
        else if (_asciiLike is { Kind: SourceStringMatchKind.Prefix or SourceStringMatchKind.Suffix } edge &&
                 MatchesEscapedEdge(field, edge) is { } edgeMatches)
        {
            return edgeMatches != IsNegated;
        }

        if (cache is null || !cache.TryRead(slot, 0, out var value))
        {
            value = field.Decode();
            if (slot >= 0)
                cache!.StoreDecoded(slot, 0, value);
        }

        return _matcher.IsMatch(value) != IsNegated;
    }

    private bool? MatchesEscapedEdge(SeparatedValuesUtf8Field field, SourcePredicateStringMatch like)
    {
        var bytes = field.EncodedValue;
        var length = like.Needle.Length;
        if (bytes.Length < length)
            return false;

        // Unescaping can only remove bytes. With no escape marker in the
        // compared edge, its bytes are unchanged even if the interior is quoted.
        var edge = like.Kind == SourceStringMatchKind.Prefix ? bytes[..length] : bytes[^length..];
        var escape = field.EscapeMode == SeparatedValuesEscapeMode.Double ? field.Quote : (byte)'\\';
        return escape.HasValue && edge.Contains(escape.Value) ? null : MatchesLiteral(edge, like);
    }

    // Null delegates to the original timed, culture-aware matcher. Only the
    // anchored slice needs to be ASCII. A non-ASCII character there can fold
    // to an ASCII letter, for example the Kelvin sign to 'k'.
    private bool? MatchesLiteral(ReadOnlySpan<byte> bytes, SourcePredicateStringMatch like)
    {
        var needle = like.Needle;
        if (bytes.Length < needle.Length)
            return false;
        if (_hasI && char.ToUpper('i', CultureInfo.CurrentCulture) != 'I')
            return null;

        switch (like.Kind)
        {
            case SourceStringMatchKind.Prefix:
                bytes = bytes[..needle.Length];
                break;
            case SourceStringMatchKind.Suffix:
                bytes = bytes[^needle.Length..];
                break;
            case SourceStringMatchKind.Contains:
                return bytes.Length <= MaxStackInputLength ? Contains(bytes, needle) : null;
        }

        return Ascii.IsValid(bytes) ? Ascii.EqualsIgnoreCase(bytes, needle) : null;
    }

    private static bool? Contains(ReadOnlySpan<byte> bytes, string needle)
    {
        Span<char> text = stackalloc char[bytes.Length];
        return Ascii.ToUtf16(bytes, text, out _) == System.Buffers.OperationStatus.Done
            ? text.Contains(needle.AsSpan(), StringComparison.OrdinalIgnoreCase)
            : null;
    }

    private bool MatchShortField(ReadOnlySpan<byte> bytes)
    {
        Span<char> text = stackalloc char[bytes.Length];
        var written = Encoding.UTF8.GetChars(bytes, text);
        return _matcher.IsMatch(text[..written]);
    }
}
