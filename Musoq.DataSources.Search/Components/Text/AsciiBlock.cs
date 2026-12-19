using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Musoq.DataSources.Search.Components.Text;

// The fast path may only treat byte positions as UTF-16 columns if every
// byte is nonzero ASCII. Other blocks go through the full UTF-8 checks.
internal readonly record struct AsciiBlock(bool Plain, bool Candidate, int LineFeeds)
{
    internal static int Width => Vector512.IsHardwareAccelerated ? 64 :
        Vector256.IsHardwareAccelerated ? 32 : Vector128.IsHardwareAccelerated ? 16 : 0;

    // A single query may run millions of iterations before tiered
    // compilation promotes the loop. Compile this leaf at full speed.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static AsciiBlock Inspect(ReadOnlySpan<byte> data, byte first, bool countLines, int width)
    {
        ref var start = ref MemoryMarshal.GetReference(data);
        var lines = 0;
        var plain = true;
        var candidate = false;
        var i = 0;
        if (width == 64 && Vector512.IsHardwareAccelerated)
        {
            var invalid = Vector512<byte>.Zero;
            var found = Vector512<byte>.Zero;
            for (; i <= data.Length - 64; i += 64)
            {
                var bytes = Vector512.LoadUnsafe(ref start, (nuint)i);
                invalid |= bytes | Vector512.Equals(bytes, Vector512<byte>.Zero);
                found |= Vector512.Equals(bytes, Vector512.Create(first));
                if (countLines)
                    lines += BitOperations.PopCount(Vector512.Equals(bytes, Vector512.Create((byte)10)).ExtractMostSignificantBits());
            }
            plain = invalid.ExtractMostSignificantBits() == 0;
            candidate = found.ExtractMostSignificantBits() != 0;
        }
        else if (width == 32 && Vector256.IsHardwareAccelerated)
        {
            var invalid = Vector256<byte>.Zero;
            var found = Vector256<byte>.Zero;
            for (; i <= data.Length - 32; i += 32)
            {
                var bytes = Vector256.LoadUnsafe(ref start, (nuint)i);
                invalid |= bytes | Vector256.Equals(bytes, Vector256<byte>.Zero);
                found |= Vector256.Equals(bytes, Vector256.Create(first));
                if (countLines)
                    lines += BitOperations.PopCount(Vector256.Equals(bytes, Vector256.Create((byte)10)).ExtractMostSignificantBits());
            }
            plain = invalid.ExtractMostSignificantBits() == 0;
            candidate = found.ExtractMostSignificantBits() != 0;
        }
        else if (width == 16 && Vector128.IsHardwareAccelerated)
        {
            var invalid = Vector128<byte>.Zero;
            var found = Vector128<byte>.Zero;
            for (; i <= data.Length - 16; i += 16)
            {
                var bytes = Vector128.LoadUnsafe(ref start, (nuint)i);
                invalid |= bytes | Vector128.Equals(bytes, Vector128<byte>.Zero);
                found |= Vector128.Equals(bytes, Vector128.Create(first));
                if (countLines)
                    lines += BitOperations.PopCount(Vector128.Equals(bytes, Vector128.Create((byte)10)).ExtractMostSignificantBits());
            }
            plain = invalid.ExtractMostSignificantBits() == 0;
            candidate = found.ExtractMostSignificantBits() != 0;
        }
        for (; i < data.Length; i++)
        {
            var value = data[i];
            plain &= value is > 0 and < 128;
            candidate |= value == first;
            if (countLines && value == 10)
                lines++;
        }
        return new AsciiBlock(plain, candidate, lines);
    }
}
