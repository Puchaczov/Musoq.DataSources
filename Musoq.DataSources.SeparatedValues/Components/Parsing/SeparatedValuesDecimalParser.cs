#nullable enable

using System;
using System.Buffers.Text;

namespace Musoq.DataSources.SeparatedValues.Components.Parsing;

internal static class SeparatedValuesDecimalParser
{
    public static bool TryParse(ReadOnlySpan<byte> value, out decimal result)
    {
        if (TryParseCompact(value, out result))
            return true;

        return Utf8Parser.TryParse(value, out result, out var consumed) && consumed == value.Length;
    }

    public static bool TryParseFiniteDouble(ReadOnlySpan<byte> value, out double result)
    {
        if (!value.IsEmpty)
        {
            var signed = value[0] is (byte)'-' or (byte)'+';
            if (TryReadSmallFraction(signed ? value[1..] : value, out var magnitude, out var scale))
            {
                // Both operands are exact in binary64. A single division rounds the
                // decimal fraction once. Apply the sign after widening to preserve -0.
                ReadOnlySpan<double> divisors =
                    [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000];
                result = (value[0] == (byte)'-' ? -(double)magnitude : magnitude) / divisors[scale];
                return true;
            }
        }

        if (Utf8Parser.TryParse(value, out result, out var consumed) && consumed == value.Length && double.IsFinite(result))
            return true;
        result = default;
        return false;
    }

    // At most nine decimal digits and one point. All other formats use the
    // normal parser for the requested result type.
    private static bool TryReadSmallFraction(ReadOnlySpan<byte> digits, out int magnitude, out byte scale)
    {
        magnitude = 0;
        scale = 0;
        if (digits.Length is < 2 or > 10)
            return false;

        var point = digits.IndexOf((byte)'.');
        if (point < 0)
            return false;

        for (var index = 0; index < digits.Length; index++)
        {
            if (index == point)
                continue;
            var digit = digits[index] - '0';
            if ((uint)digit > 9)
                return false;
            magnitude = magnitude * 10 + digit;
        }

        scale = (byte)(digits.Length - point - 1);
        return true;
    }

    private static bool TryParseCompact(ReadOnlySpan<byte> value, out decimal result)
    {
        result = default;
        if (value.IsEmpty)
            return false;

        var offset = 0;
        var negative = false;
        if (value[0] is (byte)'-' or (byte)'+')
        {
            negative = value[0] == (byte)'-';
            offset++;
            if (offset == value.Length)
                return false;
        }

        if (TryReadSmallFraction(value[offset..], out var magnitude, out var smallScale))
        {
            result = new decimal(magnitude, 0, 0, negative, smallScale);
            return true;
        }

        ulong significand = 0;
        var scale = 0;
        var digits = 0;
        var decimalPointSeen = false;

        for (; offset < value.Length; offset++)
        {
            var current = value[offset];
            if (current == (byte)'.' && !decimalPointSeen)
            {
                decimalPointSeen = true;
                continue;
            }

            var digit = (ulong)(current - (byte)'0');
            if (digit > 9)
                return false;
            if (significand > (ulong.MaxValue - digit) / 10)
                return false;

            significand = significand * 10 + digit;
            digits++;
            if (decimalPointSeen && ++scale > 28)
                return false;
        }

        if (!decimalPointSeen || digits == 0)
            return false;

        result = new decimal(
            unchecked((int)significand),
            unchecked((int)(significand >> 32)),
            0,
            negative,
            (byte)scale);
        return true;
    }
}
