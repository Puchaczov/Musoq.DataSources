#nullable enable

using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Musoq.DataSources.Search.Components.Bytes;

/// <summary>
///     Holds the exact byte values and bit masks produced by the versioned
///     byte-pattern compiler.
/// </summary>
internal sealed class SearchBytePattern
{
    public SearchBytePattern(
        ReadOnlySpan<byte> bytes,
        ReadOnlySpan<byte> masks,
        SearchByteWindowOptions? window = null)
    {
        if (bytes.Length == 0)
            throw new ArgumentException("A byte pattern must contain at least one byte.", nameof(bytes));
        if (bytes.Length != masks.Length)
            throw new ArgumentException("Byte and mask sequences must have equal lengths.", nameof(masks));

        var run = 0;
        for (var i = 0; i < masks.Length; i++)
        {
            run = masks[i] == byte.MaxValue ? run + 1 : 0;
            if (run <= AnchorLength)
                continue;
            AnchorLength = run;
            AnchorOffset = i + 1 - run;
        }

        Bytes = bytes.ToArray();
        Masks = masks.ToArray();
        Window = window ?? SearchByteWindowOptions.None;
        if (AnchorLength != Length && Length >= 16 && Vector128.IsHardwareAccelerated)
        {
            _masked = new byte[Length];
            for (var i = 0; i < Length; i++)
            {
                _masked[i] = (byte)(bytes[i] & masks[i]);
                if (BitOperations.PopCount(masks[i]) > BitOperations.PopCount(masks[_filter]))
                    _filter = i;
            }
        }
    }

    public ReadOnlyMemory<byte> Bytes { get; }

    public ReadOnlyMemory<byte> Masks { get; }

    public SearchByteWindowOptions Window { get; }

    private readonly byte[]? _masked;
    private readonly int _filter;
    private int AnchorLength { get; }
    private int AnchorOffset { get; }

    internal int Find(ReadOnlySpan<byte> input)
    {
        var last = input.Length - Length;
        if (last < 0)
            return -1;
        if (AnchorLength == Length)
            return input.IndexOf(Bytes.Span);

        if (_masked is not null)
            return FindVectorized(input, _masked, last);

        var anchor = Bytes.Span.Slice(AnchorOffset, AnchorLength);
        for (var i = 0; i <= last; i++)
        {
            if (!anchor.IsEmpty)
            {
                var skip = input.Slice(i + AnchorOffset, last - i + AnchorLength).IndexOf(anchor);
                if (skip < 0)
                    return -1;
                i += skip;
            }
            if (SearchByteScanner.Matches(input.Slice(i, Length), Bytes.Span, Masks.Span))
                return i;
        }
        return -1;
    }

    private int FindVectorized(ReadOnlySpan<byte> input, ReadOnlySpan<byte> masked, int last)
    {
        var anchor = Bytes.Span.Slice(AnchorOffset, AnchorLength);
        for (var i = 0; i <= last; i++)
        {
            if (!anchor.IsEmpty)
            {
                var skip = input.Slice(i + AnchorOffset, last - i + AnchorLength).IndexOf(anchor);
                if (skip < 0)
                    return -1;
                i += skip;
            }
            else
            {
                var skip = FindMaskedStart(input.Slice(i + _filter, last - i + 1), Masks.Span[_filter], masked[_filter]);
                if (skip < 0)
                    return -1;
                i += skip;
            }
            if (MatchesMasked(input.Slice(i, Length), masked, Masks.Span))
                return i;
        }
        return -1;
    }

    private static int FindMaskedStart(ReadOnlySpan<byte> data, byte mask, byte value)
    {
        ref var start = ref MemoryMarshal.GetReference(data);
        var i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= data.Length - 64; i += 64)
            {
                var bytes = Vector512.LoadUnsafe(ref start, (nuint)i);
                var hits = Vector512.Equals(bytes & Vector512.Create(mask), Vector512.Create(value)).ExtractMostSignificantBits();
                if (hits != 0)
                    return i + BitOperations.TrailingZeroCount(hits);
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= data.Length - 32; i += 32)
            {
                var bytes = Vector256.LoadUnsafe(ref start, (nuint)i);
                var hits = Vector256.Equals(bytes & Vector256.Create(mask), Vector256.Create(value)).ExtractMostSignificantBits();
                if (hits != 0)
                    return i + BitOperations.TrailingZeroCount(hits);
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= data.Length - 16; i += 16)
            {
                var bytes = Vector128.LoadUnsafe(ref start, (nuint)i);
                var hits = Vector128.Equals(bytes & Vector128.Create(mask), Vector128.Create(value)).ExtractMostSignificantBits();
                if (hits != 0)
                    return i + BitOperations.TrailingZeroCount(hits);
            }
        }
        for (; i < data.Length; i++)
            if ((data[i] & mask) == value)
                return i;
        return -1;
    }

    private static bool MatchesMasked(ReadOnlySpan<byte> candidate, ReadOnlySpan<byte> pattern, ReadOnlySpan<byte> masks)
    {
        ref var input = ref MemoryMarshal.GetReference(candidate);
        ref var expected = ref MemoryMarshal.GetReference(pattern);
        ref var mask = ref MemoryMarshal.GetReference(masks);
        var i = 0;
        if (Vector512.IsHardwareAccelerated)
        {
            for (; i <= pattern.Length - 64; i += 64)
            {
                var bytes = Vector512.LoadUnsafe(ref input, (nuint)i);
                if ((bytes & Vector512.LoadUnsafe(ref mask, (nuint)i)) != Vector512.LoadUnsafe(ref expected, (nuint)i))
                    return false;
            }
        }
        if (Vector256.IsHardwareAccelerated)
        {
            for (; i <= pattern.Length - 32; i += 32)
            {
                var bytes = Vector256.LoadUnsafe(ref input, (nuint)i);
                if ((bytes & Vector256.LoadUnsafe(ref mask, (nuint)i)) != Vector256.LoadUnsafe(ref expected, (nuint)i))
                    return false;
            }
        }
        if (Vector128.IsHardwareAccelerated)
        {
            for (; i <= pattern.Length - 16; i += 16)
            {
                var bytes = Vector128.LoadUnsafe(ref input, (nuint)i);
                if ((bytes & Vector128.LoadUnsafe(ref mask, (nuint)i)) != Vector128.LoadUnsafe(ref expected, (nuint)i))
                    return false;
            }
        }
        for (; i < pattern.Length; i++)
            if ((candidate[i] & masks[i]) != pattern[i])
                return false;
        return true;
    }

    public int Length => Bytes.Length;
}
