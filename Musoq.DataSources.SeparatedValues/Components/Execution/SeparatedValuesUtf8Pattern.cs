#nullable enable

using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Musoq.DataSources.Common;
using Musoq.DataSources.SeparatedValues.Components.Parsing;
using Musoq.DataSources.Structured;
using Musoq.Schema.Optimization;

namespace Musoq.DataSources.SeparatedValues.Components.Execution;

/// <summary>A bound string predicate, shared by ordinary and indexed CSV records.</summary>
internal sealed class SeparatedValuesUtf8Pattern
{
    private const int MaxStackInputLength = 256;
    private const int MaxCachedInputLength = 64;
    private const int CacheCapacity = 1024;
    private const int MaxProbes = 4;
    private readonly ProviderRegex.Matcher _matcher;
    private readonly SourcePredicateStringMatch? _asciiLike;
    private readonly bool _hasI;
    private readonly LiteralRegex? _literalRegex;
    private readonly string? _regexCulture;
    private MatchEntry?[]? _results;
    private int _occupied;

    private sealed record MatchEntry(byte[] Value, bool Matched);

    internal SeparatedValuesUtf8Pattern(SourcePredicatePatternMatch pattern)
    {
        _matcher = ProviderRegex.Prepare(pattern);
        IsNegated = pattern.IsNegated;
        if (pattern is SourcePredicateRegexMatch regex)
        {
            _literalRegex = LiteralRegex.TryCreate(regex.Pattern);
            if (_literalRegex is not null)
                return;

            _regexCulture = CultureInfo.CurrentCulture.Name;
            _results = new MatchEntry?[CacheCapacity];
        }
        else if (pattern is SourcePredicateStringMatch like && Ascii.IsValid(like.Needle))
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
        if (_literalRegex is not null)
            return _literalRegex.Matches(bytes);

        var entries = Volatile.Read(ref _results);
        if (entries is null || bytes.Length > MaxCachedInputLength || CultureInfo.CurrentCulture.Name != _regexCulture)
            return DecodeAndMatch(bytes);

        // A record program can be shared by workers. Publish immutable results
        // only after a successful timed match and always verify the entire key.
        var index = (int)(StructuredStringPool.GetPoolHash(bytes) & (uint)(entries.Length - 1));
        for (var probe = 0; probe < MaxProbes; ++probe)
        {
            var entry = Volatile.Read(ref entries[index]);
            if (entry is null)
            {
                var matched = DecodeAndMatch(bytes);
                if (Interlocked.CompareExchange(ref entries[index], new MatchEntry(bytes.ToArray(), matched), null) is null &&
                    Interlocked.Increment(ref _occupied) >= entries.Length * 3 / 4)
                {
                    // High cardinality. Stop probing and release the cached field values.
                    Volatile.Write(ref _results, null);
                }
                return matched;
            }

            if (bytes.SequenceEqual(entry.Value))
                return entry.Matched;
            index = (index + 1) & (entries.Length - 1);
        }

        return DecodeAndMatch(bytes);
    }

    // Only unescaped, case-sensitive ASCII literals with optional outer anchors.
    // The full expression has already been validated by the timed matcher.
    private sealed class LiteralRegex(byte[] needle, bool start, bool end)
    {
        public static LiteralRegex? TryCreate(string pattern)
        {
            if (pattern.Length > MaxStackInputLength + 2)
                return null;

            var start = pattern.StartsWith('^');
            var end = pattern.EndsWith('$');
            var literal = pattern[(start ? 1 : 0)..(end ? pattern.Length - 1 : pattern.Length)];
            if (literal.Length is 0 or > MaxStackInputLength ||
                !Ascii.IsValid(literal) || Regex.Escape(literal) != literal)
                return null;

            return new LiteralRegex(Encoding.ASCII.GetBytes(literal), start, end);
        }

        public bool Matches(ReadOnlySpan<byte> bytes)
        {
            if (!end)
                return start ? bytes.StartsWith(needle) : bytes.IndexOf(needle) >= 0;

            // .NET $ also accepts the position before a final LF. Regex.Escape
            // excludes line feeds from the literal, so only this end can match.
            if (!bytes.IsEmpty && bytes[^1] == (byte)'\n')
                bytes = bytes[..^1];
            return start ? bytes.SequenceEqual(needle) : bytes.EndsWith(needle);
        }
    }

    private bool DecodeAndMatch(ReadOnlySpan<byte> bytes)
    {
        Span<char> text = stackalloc char[bytes.Length];
        var written = Encoding.UTF8.GetChars(bytes, text);
        return _matcher.IsMatch(text[..written]);
    }
}
