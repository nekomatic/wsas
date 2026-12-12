using System.Runtime.CompilerServices;

namespace WSAS.Core.Internal.Math;

internal static class TemperatureMath
{
    public const short MinValidTenths = -999;
    public const short MaxValidTenths = 999;
    public const int MaxFormattedByteLength = 5; // "-99.9"

    // Single unsigned comparison checks [-999, 999] tenths in one branch.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsValidTenths(short tenths)
        => (uint)(tenths - MinValidTenths) <= (uint)(MaxValidTenths - MinValidTenths);

    public static bool TryParseTenths(ReadOnlySpan<byte> utf8Bytes, out short tenths)
    {
        tenths = 0;
        int len = utf8Bytes.Length;
        if (len == 0)
        {
            return false;
        }

        int pos = 0;
        bool negative = false;
        // Optional leading '-' sign; '+12.3' fails the digit check below as JSON forbids '+'.
        if (utf8Bytes[0] == (byte)'-')
        {
            negative = true;
            pos = 1;
            if (pos >= len)
            {
                return false;
            }
        }

        uint firstDigit = (uint)(utf8Bytes[pos] - (byte)'0');
        if (firstDigit > 9u)
        {
            return false;
        }

        int whole = (int)firstDigit;
        pos++;

        // Parse optional second whole digit (values are bounded to [-99.9, 99.9]).
        if (pos < len)
        {
            byte next = utf8Bytes[pos];
            if (next != (byte)'.')
            {
                // JSON forbids leading zeros such as 00.0 or 01.5.
                if (firstDigit == 0u)
                {
                    return false;
                }

                uint secondDigit = (uint)(next - (byte)'0');
                if (secondDigit > 9u)
                {
                    return false;
                }

                whole = whole * 10 + (int)secondDigit;
                pos++;
            }
        }

        // Fractional part is optional; when '.' is present, require exactly one digit.
        int frac = 0;
        if (pos < len)
        {
            if (utf8Bytes[pos] != (byte)'.')
            {
                return false;
            }

            pos++;
            // Must have exactly one fractional digit after '.'.
            if (pos != len - 1)
            {
                return false;
            }

            uint fracDigit = (uint)(utf8Bytes[pos] - (byte)'0');
            if (fracDigit > 9u)
            {
                return false;
            }

            frac = (int)fracDigit;
        }

        // Combine into fixed-point tenths (-0.0 normalizes cleanly to 0).
        int value = whole * 10 + frac;
        if (value > MaxValidTenths)
        {
            return false;
        }

        tenths = (short)(negative ? -value : value);
        return true;
    }

    public static bool TryFormatTenths(short tenths, Span<byte> destination, out int bytesWritten)
    {
        bytesWritten = 0;
        if (!IsValidTenths(tenths) || destination.Length < MaxFormattedByteLength)
        {
            return false;
        }

        int pos = 0;
        int abs = tenths;
        if (tenths < 0)
        {
            destination[pos++] = (byte)'-';
            abs = -tenths;
        }

        // Split into whole and tenths digits so values like 120 always format as '12.0'.
        int whole = abs / 10;
        int frac = abs % 10;

        if (whole >= 10)
        {
            destination[pos++] = (byte)('0' + (whole / 10));
            destination[pos++] = (byte)('0' + (whole % 10));
        }
        else
        {
            destination[pos++] = (byte)('0' + whole);
        }

        destination[pos++] = (byte)'.';
        destination[pos++] = (byte)('0' + frac);
        bytesWritten = pos;
        return true;
    }

    // Scale = 1 guarantees exact base-10 representation and preserves trailing '.0'.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal TenthsToDecimal(short tenths)
    {
        bool isNegative = tenths < 0;
        int abs = isNegative ? -tenths : tenths;
        return new decimal(abs, 0, 0, isNegative, scale: 1);
    }
}
