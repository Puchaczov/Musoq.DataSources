#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Threading;
using Musoq.DataSources.Search.Components.Contracts;
using Musoq.DataSources.Search.Components.Execution;
using Musoq.DataSources.Search.Components.Diagnostics;
using Musoq.DataSources.Search.Components.Testing;
using Musoq.DataSources.Search.Entities;
using Musoq.DataSources.Search.Components.Many;

namespace Musoq.DataSources.Search.Components.Text;

// Provisional results belong to a single file. Only a fully validated file
// can publish them. A malformed tail leaves the normal reader in charge.
internal sealed class Utf8LiteralScan(byte[] needle, string literal, Type rowType, bool retainLineText,
    bool ignoreCase = false, int? lineLimit = null) : IDisposable
{
    internal static byte[]? Compile<TRow>(SearchRequest request)
    {
        if (request.Limits.MaxInFlightOutputBytes != SearchResourceLimits.Unlimited ||
            request.PatternMode != SearchPatternMode.Literal || request.EncodingMode != SearchEncodingMode.Auto ||
            request.WholeWord ||
            (request.CaseMode != SearchCaseMode.Sensitive &&
             (request.CaseMode != SearchCaseMode.Insensitive || typeof(TRow) != typeof(SearchCount) ||
              !Ascii.IsValid(request.Literal))) ||
            request.HasExplicitMaxRecordBytes || request.Context.IsEnabled ||
            request.Limits.MaxMatchCount != SearchResourceLimits.Unlimited ||
            request.Literal.Contains('\n') || !IsWellFormed(request.Literal))
            return null;

        var bytes = Encoding.UTF8.GetBytes(request.Literal);
        return bytes.Length <= 4096 ? bytes : null;
    }

    private static bool IsWellFormed(ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(text, out _, out var consumed) != OperationStatus.Done)
                return false;
            text = text[consumed..];
        }
        return true;
    }

    private const int MaxProvisionalHits = 256;
    private const int BlockBytes = 64 * 1024;
    private SearchManyLiteralMatcher.LiteralPlan? _many;
    private long[]? _next;
    private List<MatchSpan>? _manyHits;
    private Action<IReadOnlyList<MatchSpan>>? _acceptBatch;

    internal static Utf8LiteralScan? ForMany(SearchManyMixedPlan plan)
    {
        var options = plan.Options;
        if (plan.RegexPatterns.Length != 0 || plan.LiteralPlan?.Starts is null ||
            options.HasExplicitMaxRecordBytes || options.Context.IsEnabled ||
            options.EncodingMode != SearchEncodingMode.Auto ||
            options.Limits.MaxMatchCount != SearchResourceLimits.Unlimited ||
            options.Limits.MaxInFlightOutputBytes != SearchResourceLimits.Unlimited)
            return null;
        return new Utf8LiteralScan([], string.Empty, typeof(SearchMatch), false) { _many = plan.LiteralPlan };
    }

    private readonly bool _existence = rowType == typeof(SearchFile);
    private readonly bool _positions = rowType == typeof(SearchMatch) || rowType == typeof(SearchLine);
    private readonly bool _lineRows = rowType == typeof(SearchLine);
    private List<(MatchSpan Span, long LineOffset, string? Text)>? _hits;
    private long _offset;
    private long _line = 1;
    private long _continuedColumn;
    private long _lineOffset;
    private bool _pendingLine;
    private int? _remainingLines = lineLimit;
    private bool _prefixComplete;
    private int _textBytes;
    private long _occurrences;
    private long _lines;
    private bool _matchedLine;
    private Stream? _replay;
    private long _dataOffset;
    internal bool Complete { get; private set; }
    internal (long Occurrences, long Lines) Totals => (_occurrences, _lines);
    internal bool NeedsReplay => _replay is not null;

    public void Dispose() => Interlocked.Exchange(ref _replay, null)?.Dispose();

    internal bool IsBinary(Stream stream, CancellationToken token)
    {
        _dataOffset = stream.Position;
        return Scan(stream, token, null);
    }

    private bool Scan(Stream stream, CancellationToken token, ISearchTextScanSink? sink)
    {
        _offset = _dataOffset;
        _line = 1;
        _lineOffset = _offset;
        _continuedColumn = 0;
        var validateOnly = false;
        var singleStart = !ignoreCase && (_many is null || _many.SingleStart.HasValue);
        var first = _many is null ? needle[0] : _many.SingleStart.GetValueOrDefault();
        // The small-file snapshot is already immutable and owned by the
        // caller. A complete block can be inspected in place, including replay.
        ArraySegment<byte> snapshot = default;
        var direct = stream is MemoryStream memory && memory.Length <= BlockBytes &&
                     memory.TryGetBuffer(out snapshot);
        var buffer = direct ? null : ArrayPool<byte>.Shared.Rent(BlockBytes * 2);
        try
        {
            var carry = 0;
            var valid = true;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = direct ? 0 : stream.Read(buffer!, carry, BlockBytes);
                var data = direct ? snapshot.AsSpan((int)_dataOffset) : buffer.AsSpan(0, carry + read);
                SearchTestHooks.Measure("bytes", direct ? data.Length : read);
                SearchTestHooks.Checkpoint();
                token.ThrowIfCancellationRequested();
                var inspect = valid && AsciiBlock.Width != 0 && data.Length >= 512;
                var info = inspect
                    ? AsciiBlock.Inspect(data, first, _positions && singleStart && !validateOnly && !_prefixComplete, AsciiBlock.Width)
                    : default;
                if (!info.Plain && data.Contains((byte)0))
                    return true;

                // Keep possible cross-block starts and never bisect a UTF-8 scalar.
                var end = data.Length;
                if (_positions && read != 0 && valid && !_prefixComplete)
                {
                    end = data.LastIndexOf((byte)'\n') + 1;
                    if (data.Length - end > BlockBytes)
                    {
                        // A record longer than the carry buffer can be streamed
                        // when no text or many-pattern state needs retaining.
                        if (_many is null && !(_lineRows && retainLineText))
                            end = SafeEnd(data);
                        else
                            valid = false;
                    }
                    if (_lineRows && retainLineText && end > BlockBytes && data.IndexOf((byte)'\n') >= BlockBytes)
                        valid = false;
                }
                else if (read != 0 && valid)
                    end = SafeEnd(data);
                // Invariant case folding agrees with ASCII only when both inputs are ASCII.
                // Discard all provisional totals if a later block requires the Unicode matcher.
                valid = valid && (info.Plain || (ignoreCase ? Ascii.IsValid(data) : Utf8.IsValid(data[..end])));
                if (valid && !validateOnly && !_prefixComplete)
                    ProcessBlock(data, ref end, info, singleStart, sink, token, ref validateOnly);

                if (read == 0)
                {
                    Complete = valid;
                    if (Complete && validateOnly)
                    {
                        // The reader transfers ownership only after full validation.
                        _replay = stream;
                        SearchTestHooks.Measure("replays");
                    }
                    else if (valid && _replay is null)
                        SearchTestHooks.Measure("spans", _hits?.Count ?? _manyHits?.Count ?? 0);
                    return false;
                }
                carry = valid ? data.Length - end : 0;
                if (carry != 0)
                    data[end..].CopyTo(buffer);
            }
        }
        finally
        {
            if (buffer is not null)
                ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Retain every possible cross-block start. The next block must
    // start at a UTF-8 scalar boundary even if the last read split one.
    private int SafeEnd(ReadOnlySpan<byte> data)
    {
        var end = Math.Max(0, data.Length - needle.Length - 3);
        var lowerBound = Math.Max(0, end - 3);
        while (end > lowerBound && (data[end] & 0xc0) == 0x80)
            end--;
        return end;
    }

    private void ProcessBlock(ReadOnlySpan<byte> data, ref int end, AsciiBlock info, bool singleStart,
        ISearchTextScanSink? sink, CancellationToken token, ref bool validateOnly)
    {
        if (end == 0)
            return;
        var partial = _positions && end < data.Length && data[end - 1] != (byte)'\n';
        if (singleStart && info.Plain && !info.Candidate && !partial && !_pendingLine)
        {
            if (_positions)
            {
                // The withheld partial line has no LF.
                _line += info.LineFeeds;
                _offset += end;
                _lineOffset = _offset;
                _continuedColumn = 0;
            }
            else if (_matchedLine && data[..end].Contains((byte)'\n'))
                _matchedLine = false;
        }
        else if (_positions)
        {
            var collected = _many is null
                ? Collect(partial ? data : data[..end], ref end, partial, info.Plain, sink, token)
                : CollectMany(data[..end], _many);
            if (!collected)
            {
                _hits = null;
                _manyHits = null;
                _next = null;
                validateOnly = true;
            }
        }
        else if (!_existence || _occurrences == 0)
            end = Consume(data, end);
    }

    // A single block can visit thousands of hits before tier promotion.
    // Optimize the three inner match loops on their first invocation.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int IndexOfIgnoreCase(ReadOnlySpan<byte> data)
    {
        var first = needle[0];
        var alternate = (uint)((first | 32) - 'a') <= 'z' - 'a' ? (byte)(first ^ 32) : first;
        var last = data.Length - needle.Length;
        for (var start = 0; start <= last; start++)
        {
            var skip = data[start..(last + 1)].IndexOfAny(first, alternate);
            if (skip < 0)
                break;
            start += skip;
            if (Ascii.EqualsIgnoreCase(data.Slice(start, needle.Length), needle))
                return start;
        }
        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private int Consume(ReadOnlySpan<byte> data, int end)
    {
        var position = 0;
        while (position < end)
        {
            var skip = ignoreCase ? IndexOfIgnoreCase(data[position..]) : data[position..].IndexOf(needle);
            var hit = skip < 0 ? end : Math.Min(end, position + skip);
            if (data[position..hit].Contains((byte)'\n'))
                _matchedLine = false;
            if (hit == end)
                break;
            _occurrences++;
            if (!_matchedLine)
                _lines++;
            _matchedLine = true;
            position = hit + needle.Length;
            if (_existence)
                break;
        }
        return Math.Max(end, position);
    }

    private bool CollectMany(ReadOnlySpan<byte> block, SearchManyLiteralMatcher.LiteralPlan plan)
    {
        var state = 0;
        var cursor = 0;
        long column = 0;
        for (var i = 0; i < block.Length; i++)
        {
            if (state == 0)
            {
                var skip = block[i..].IndexOfAny(plan.Starts!);
                if (skip < 0)
                    break;
                i += skip;
            }
            state = SearchManyLiteralMatcher.Transition(plan.Nodes, state, (char)block[i]);
            if (state == 0 || plan.Nodes[state].Outputs.Count == 0)
                continue;

            var consumed = block[cursor..(i + 1)];
            var last = consumed.LastIndexOf((byte)'\n');
            if (last >= 0)
            {
                _line += consumed.Count((byte)'\n');
                column = 0;
                consumed = consumed[(last + 1)..];
            }
            column += Encoding.UTF8.GetCharCount(consumed);
            cursor = i + 1;
            _next ??= new long[plan.Patterns.Length];
            foreach (var id in plan.Nodes[state].Outputs)
            {
                var pattern = plan.Patterns[id];
                var start = _offset + cursor - pattern.Length;
                if (start < _next[id])
                    continue;
                _manyHits ??= [];
                if (_manyHits.Count == MaxProvisionalHits)
                {
                    if (_acceptBatch is null)
                        return false;
                    FlushMany();
                }
                _next[id] = _offset + cursor;
                _manyHits.Add(new MatchSpan(start, pattern.Length, _line, column - pattern.Length, start, pattern.Length)
                    { PatternId = pattern.Id, MatchText = pattern.Text });
            }
        }
        _line += block[cursor..].Count((byte)'\n');
        _offset += block.Length;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool Collect(ReadOnlySpan<byte> block, ref int end, bool partial, bool ascii,
        ISearchTextScanSink? sink, CancellationToken token)
    {
        var cursor = 0;
        var lineStart = 0;
        string? pendingText = null;
        var delivered = 0;
        var column = _continuedColumn;
        while (cursor < end)
        {
            var skip = block[cursor..].IndexOf(needle);
            if (skip < 0)
                break;
            var hit = cursor + skip;
            if (hit >= end)
                break;
            var prefix = block[cursor..hit];
            var last = prefix.LastIndexOf((byte)'\n');
            if (last >= 0)
            {
                var previousLine = _line;
                _line += prefix.Count((byte)'\n');
                if (_pendingLine)
                {
                    sink!.CompleteLine(previousLine, pendingText, _lineOffset);
                    _pendingLine = false;
                }
                lineStart = cursor + last + 1;
                _lineOffset = _offset + lineStart;
                column = 0;
                prefix = prefix[(last + 1)..];
            }
            // Keep every occurrence on the final requested line. Once another line
            // begins, finish classifying the file without staging any further hits.
            if (sink is null && _remainingLines.HasValue &&
                (_hits is null || _hits[^1].Span.LineNumber != _line))
            {
                if (_remainingLines == 0)
                {
                    _prefixComplete = true;
                    return true;
                }
                _remainingLines--;
            }
            column += ascii ? prefix.Length : Encoding.UTF8.GetCharCount(prefix);
            if (sink is null && _hits?.Count == MaxProvisionalHits)
                return false;

            string? text = null;
            if (_lineRows && retainLineText &&
                (sink is null ? _hits is null || _hits[^1].Span.LineNumber != _line : !_pendingLine))
            {
                var value = block[lineStart..];
                var lf = value.IndexOf((byte)'\n');
                if (lf >= 0)
                    value = value[..(lf + 1)];
                if (sink is null && (_textBytes += value.Length) > BlockBytes)
                    return false;
                text = Encoding.UTF8.GetString(value);
            }

            var span = new MatchSpan(0, literal.Length, _line, column, _offset + hit, needle.Length)
                { MatchText = literal };
            if (sink is null)
            {
                _hits ??= [];
                _hits.Add((span, _lineOffset, text));
            }
            else
            {
                if ((delivered++ & 255) == 0)
                    token.ThrowIfCancellationRequested();
                sink.AcceptMatch(span);
                if (_lineRows && !_pendingLine)
                {
                    pendingText = text;
                    _pendingLine = true;
                }
            }
            cursor = hit + needle.Length;
            column += literal.Length;
        }
        if (partial)
        {
            end = Math.Max(end, cursor);
            _continuedColumn = column + Encoding.UTF8.GetCharCount(block[cursor..end]);
        }
        else
        {
            if (_pendingLine)
                sink!.CompleteLine(_line, pendingText, _lineOffset);
            _pendingLine = false;
            _continuedColumn = 0;
            _lineOffset = _offset + end;
            if (sink is null && _remainingLines == 0)
                _prefixComplete = true;
        }
        if (delivered != 0)
            SearchTestHooks.Measure("spans", delivered);
        _line += block[cursor..end].Count((byte)'\n');
        _offset += end;
        return true;
    }

    private void FlushMany()
    {
        if (_manyHits is not { Count: > 0 })
            return;
        if (NeedsReplay)
            SearchTestHooks.Measure("spans", _manyHits.Count);
        _acceptBatch!(_manyHits);
        _manyHits.Clear();
    }

    internal void DeliverMany(string path, Action<IReadOnlyList<MatchSpan>> acceptBatch, CancellationToken token)
    {
        _acceptBatch = acceptBatch;
        if (NeedsReplay)
            Replay(path, null, token);
        FlushMany();
    }

    private void Replay(string path, ISearchTextScanSink? sink, CancellationToken token)
    {
        try
        {
            _replay!.Position = _dataOffset;
            if (Scan(_replay, token, sink) || !Complete)
                throw new SearchSourceChangedException(path);
        }
        catch (Exception exception) when (exception is not ISearchDiagnosticException &&
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new SearchSourceReadException(SearchDiagnosticCatalog.SourceReadFailed(path), exception);
        }
    }

    internal void Deliver(string path, ISearchTextScanSink sink, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_replay is not null)
        {
            Replay(path, sink, token);
            return;
        }
        if (_hits is not null)
        {
            for (var i = 0; i < _hits.Count;)
            {
                var first = _hits[i];
                do
                {
                    token.ThrowIfCancellationRequested();
                    sink.AcceptMatch(_hits[i++].Span);
                }
                while (i < _hits.Count && _hits[i].Span.LineNumber == first.Span.LineNumber);
                if (_lineRows)
                    sink.CompleteLine(first.Span.LineNumber, first.Text, first.LineOffset);
            }
        }
        else if (sink is SearchCountSink counts)
            counts.SetTotals(_occurrences, _lines);
        else if (_occurrences > 0)
            sink.AcceptMatch(default);
    }
}
