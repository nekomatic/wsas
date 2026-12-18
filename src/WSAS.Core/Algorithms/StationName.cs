using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;

namespace WSAS.Core.Algorithms;

internal static class StationName
{
    internal const int MinByteLength = 1;
    internal const int MaxByteLength = 100;
    internal const int MaxFoldedByteBufferSize = 256;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Result<AggregationError, Unit> ValidateByteLength(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
    {
        if ((uint)(utf8Name.Length - MinByteLength) > MaxByteLength - MinByteLength)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.ParserInvalidStationName,
                $"Station name UTF-8 byte length ({utf8Name.Length}) must be between {MinByteLength} and {MaxByteLength} bytes.",
                lineNumber));
        }

        return Result<AggregationError, Unit>.Ok(Unit.Value);
    }

    internal static Result<AggregationError, int> TryFoldToUtf8(
        ReadOnlySpan<byte> utf8Name,
        Span<byte> destination,
        long lineNumber = 0)
    {
        if ((uint)(utf8Name.Length - MinByteLength) > MaxByteLength - MinByteLength)
        {
            return Result<AggregationError, int>.Err(new AggregationError(
                AggregationErrorCode.ParserInvalidStationName,
                $"Station name UTF-8 byte length ({utf8Name.Length}) must be between {MinByteLength} and {MaxByteLength} bytes.",
                lineNumber));
        }

        if (destination.Length < MaxFoldedByteBufferSize)
        {
            return Result<AggregationError, int>.Err(new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                $"Destination buffer must be at least {MaxFoldedByteBufferSize} bytes.",
                lineNumber));
        }

        for (int i = 0; i < utf8Name.Length; i++)
        {
            byte b = utf8Name[i];
            if (b >= 0x80)
            {
                return FoldUnicodeUtf8(utf8Name, destination, i, lineNumber);
            }

            if ((uint)(b - (byte)'\t') <= (byte)'\r' - (byte)'\t')
            {
                // Normalize individual ASCII whitespace characters 1-to-1 to ASCII space without collapsing or trimming.
                destination[i] = (byte)' ';
            }
            else
            {
                destination[i] = (uint)(b - (byte)'A') <= ('Z' - 'A') ? (byte)(b | 0x20) : b;
            }
        }

        return Result<AggregationError, int>.Ok(utf8Name.Length);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong ComputeHash(ReadOnlySpan<byte> foldedUtf8, ulong seed)
    {
        const ulong fnvOffsetBasis = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;

        ulong hash = fnvOffsetBasis ^ seed;
        // ReSharper disable once ForCanBeConvertedToForeach
        for (int i = 0; i < foldedUtf8.Length; i++)
        {
            hash ^= foldedUtf8[i];
            hash *= fnvPrime;
        }

        // Murmur3 64-bit finalizer for strong avalanche across short keys.
        hash ^= hash >> 33;
        hash *= 0xff51afd7ed558ccdUL;
        hash ^= hash >> 33;
        hash *= 0xc4ceb9fe1a85ec53UL;
        hash ^= hash >> 33;
        return hash;
    }

    internal static Result<AggregationError, string> TryToCamelCase(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
    {
        if ((uint)(utf8Name.Length - MinByteLength) > MaxByteLength - MinByteLength)
        {
            return Result<AggregationError, string>.Err(new AggregationError(
                AggregationErrorCode.ParserInvalidStationName,
                $"Station name UTF-8 byte length ({utf8Name.Length}) must be between {MinByteLength} and {MaxByteLength} bytes.",
                lineNumber));
        }

        Span<char> output = stackalloc char[128];
        int charPos = 0;
        bool startOfWord = true;
        ReadOnlySpan<byte> remaining = utf8Name;

        while (!remaining.IsEmpty)
        {
            OperationStatus status = Rune.DecodeFromUtf8(remaining, out Rune rune, out int bytesConsumed);
            if (status != OperationStatus.Done)
            {
                return Result<AggregationError, string>.Err(new AggregationError(
                    AggregationErrorCode.ParserInvalidStationName,
                    "Station name contains invalid UTF-8 byte sequences.",
                    lineNumber));
            }

            Rune transformed;
            if (Rune.IsLetter(rune))
            {
                transformed = startOfWord ? Rune.ToUpperInvariant(rune) : Rune.ToLowerInvariant(rune);
                startOfWord = false;
            }
            else if (Rune.IsDigit(rune))
            {
                transformed = rune;
                startOfWord = false;
            }
            else if (rune.Value is '\'' or '\u2019')
            {
                // Apostrophes stay inside words (e.g. "st. john's" -> "St. John's") while preserving leading word-start state.
                transformed = rune;
            }
            else if (Rune.IsWhiteSpace(rune))
            {
                // Normalize individual whitespace characters 1-to-1 to ASCII space without collapsing or trimming.
                transformed = new Rune(' ');
                startOfWord = true;
            }
            else
            {
                transformed = rune;
                startOfWord = true;
            }

            if (!transformed.TryEncodeToUtf16(output[charPos..], out int charsWritten))
            {
                return Result<AggregationError, string>.Err(new AggregationError(
                    AggregationErrorCode.ParserInvalidStationName,
                    "Station name Camel Case representation exceeded internal buffer size.",
                    lineNumber));
            }

            charPos += charsWritten;
            remaining = remaining[bytesConsumed..];
        }

        return Result<AggregationError, string>.Ok(new string(output[..charPos]));
    }

    private static Result<AggregationError, int> FoldUnicodeUtf8(
        ReadOnlySpan<byte> utf8Name,
        Span<byte> destination,
        int nonAsciiIndex,
        long lineNumber)
    {
        int outPos = nonAsciiIndex;
        ReadOnlySpan<byte> remaining = utf8Name[nonAsciiIndex..];

        while (!remaining.IsEmpty)
        {
            OperationStatus status = Rune.DecodeFromUtf8(remaining, out Rune rune, out int bytesConsumed);
            if (status != OperationStatus.Done)
            {
                return Result<AggregationError, int>.Err(new AggregationError(
                    AggregationErrorCode.ParserInvalidStationName,
                    "Station name contains invalid UTF-8 byte sequences.",
                    lineNumber));
            }

            if (Rune.IsWhiteSpace(rune))
            {
                if ((uint)outPos >= (uint)destination.Length)
                {
                    return Result<AggregationError, int>.Err(new AggregationError(
                        AggregationErrorCode.ParserInvalidStationName,
                        "Station name case-folded representation exceeded internal buffer size.",
                        lineNumber));
                }

                destination[outPos++] = (byte)' ';
            }
            else
            {
                Rune lowered = Rune.ToLowerInvariant(rune);
                if (!lowered.TryEncodeToUtf8(destination[outPos..], out int written))
                {
                    return Result<AggregationError, int>.Err(new AggregationError(
                        AggregationErrorCode.ParserInvalidStationName,
                        "Station name case-folded representation exceeded internal buffer size.",
                        lineNumber));
                }

                outPos += written;
            }

            remaining = remaining[bytesConsumed..];
        }

        return Result<AggregationError, int>.Ok(outPos);
    }
}
