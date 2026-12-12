using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace WSAS.Client.Configuration;

internal static class MeasurementCountParser
{
    private const long Thousand = 1_000L;
    private const long Million = 1_000_000L;

    public static bool TryParse(
        string? rawValue,
        out long resolvedCount,
        [MaybeNullWhen(true)] out string error)
    {
        resolvedCount = 0;

        if (string.IsNullOrEmpty(rawValue) || rawValue.Length == 0 || char.IsWhiteSpace(rawValue[0]) || char.IsWhiteSpace(rawValue[^1]))
        {
            error = "Measurement count must be an integer or <integer>k / <integer>m without surrounding whitespace.";
            return false;
        }

        ReadOnlySpan<char> span = rawValue.AsSpan();
        long multiplier = 1L;
        char last = span[^1];

        if (last is 'k' or 'K')
        {
            multiplier = Thousand;
            span = span[..^1];
        }
        else if (last is 'm' or 'M')
        {
            multiplier = Million;
            span = span[..^1];
        }

        if (!IsStrictSignedDigits(span))
        {
            error = $"Invalid measurement count '{rawValue}'. Expected an integer or <integer>k / <integer>m (for example: 10000, 500k, 10m).";
            return false;
        }

        if (!long.TryParse(span, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long baseValue))
        {
            error = $"Measurement count '{rawValue}' overflows 64-bit signed integer limits.";
            return false;
        }

        try
        {
            resolvedCount = checked(baseValue * multiplier);
            error = null!;
            return true;
        }
        catch (OverflowException)
        {
            error = $"Measurement count '{rawValue}' overflows 64-bit signed integer limits.";
            return false;
        }
    }

    private static bool IsStrictSignedDigits(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
            return false;

        int start = span[0] == '-' ? 1 : 0;
        if (start >= span.Length)
            return false;

        for (int i = start; i < span.Length; i++)
        {
            if ((uint)(span[i] - '0') > 9u)
                return false;
        }

        return true;
    }
}
