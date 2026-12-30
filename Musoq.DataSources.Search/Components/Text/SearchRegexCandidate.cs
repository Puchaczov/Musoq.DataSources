#nullable enable

using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Musoq.DataSources.Search.Components.Text;

// A necessary condition only. Never count from this test. The regex still decides
// all matches, including whole-word boundaries and multiple occurrences.
internal readonly record struct SearchRegexCandidate(string? Literal, int Offset)
{
    internal static SearchRegexCandidate Create(Regex regex)
    {
        if (regex.Options != (RegexOptions.NonBacktracking | RegexOptions.CultureInvariant))
            return default;

        var pattern = regex.ToString();
        if (pattern.Contains('|'))
            return default;

        // A leading fixed-width range consumes one UTF-16 code unit per repetition.
        // Recognize only simple ranges. Reject optional or repeated delimiters.
        if (pattern.StartsWith("^[", StringComparison.Ordinal))
        {
            var match = AnchoredRange.Match(pattern);
            return match.Success
                ? new(match.Groups[2].Value, int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
                : default;
        }

        var length = 0;
        while (length < pattern.Length &&
               (char.IsAsciiLetterOrDigit(pattern[length]) || pattern[length] is ' ' or '-' or '_' or ':' or '='))
            length++;
        if (length < pattern.Length && pattern[length] is '?' or '*' or '{')
            length--;
        return length >= 2 ? new(pattern[..length], -1) : default;
    }

    private static readonly Regex AnchoredRange = new(
        @"\A\^\[[a-zA-Z0-9]-[a-zA-Z0-9]\]\{([1-9][0-9]{0,3})\}([a-zA-Z0-9 :=_-])(?![*?{])",
        RegexOptions.CultureInvariant, SearchRegexBackend.MatchTimeout);

    internal bool MayMatch(ReadOnlySpan<char> line) =>
        Literal is null || (Offset < 0
            ? line.Contains(Literal, StringComparison.Ordinal)
            : line.Length > Offset && line[Offset] == Literal[0]);
}
