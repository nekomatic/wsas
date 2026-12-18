using System.Runtime.CompilerServices;
using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal static class ExperimentalTemperatureParser
{
    private const byte Zero = (byte)'0';
    private const byte Nine = (byte)'9';
    private const byte Dot = (byte)'.';
    private const byte Minus = (byte)'-';

    public static Result<PipelineError, short> ParseTenths(ReadOnlySpan<byte> rawTemperature, long lineNumber)
    {
        if (rawTemperature.IsEmpty)
        {
            return PipelineResult.InvalidTemperature<short>("Temperature value cannot be empty.", lineNumber);
        }

        int i = 0;
        bool isNegative = false;

        if (rawTemperature[i] == Minus)
        {
            isNegative = true;
            i++;
        }

        // Valid forms after optional '-': "d.d" (3 bytes) or "dd.d" (4 bytes).
        int remaining = rawTemperature.Length - i;
        if (remaining != 3 && remaining != 4)
        {
            return PipelineResult.InvalidTemperature<short>(
                "Temperature must be in [-99.9, 99.9] with exactly one decimal digit.",
                lineNumber);
        }

        int intPart;
        if (remaining == 3)
        {
            if (!TryDigit(rawTemperature[i], out int d0) || rawTemperature[i + 1] != Dot)
            {
                return PipelineResult.InvalidTemperature<short>("Temperature must match d.d or dd.d format.", lineNumber);
            }

            intPart = d0;
            i += 2;
        }
        else
        {
            // Disallow leading zeros like "01.2" or "-00.5".
            if (!TryDigit(rawTemperature[i], out int d0) || d0 == 0 ||
                !TryDigit(rawTemperature[i + 1], out int d1) || rawTemperature[i + 2] != Dot)
            {
                return PipelineResult.InvalidTemperature<short>(
                    "Two-digit temperature must not have a leading zero and must contain a decimal point.",
                    lineNumber);
            }

            intPart = (d0 * 10) + d1;
            i += 3;
        }

        if (!TryDigit(rawTemperature[i], out int frac))
        {
            return PipelineResult.InvalidTemperature<short>(
                "Temperature fractional part must be a single ASCII digit.",
                lineNumber);
        }

        int tenths = (intPart * 10) + frac;
        short signedTenths = (short)(isNegative ? -tenths : tenths);
        return PipelineResult.Ok(signedTenths);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryDigit(byte b, out int digit)
    {
        if (b < Zero || b > Nine)
        {
            digit = 0;
            return false;
        }

        digit = b - Zero;
        return true;
    }
}
