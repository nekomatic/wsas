using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal static class Results
{
    public static Result<ErrorResult, TValue> CreateError<TValue>(ErrorCode errorCode, string message) where TValue : notnull
    {
        return new ErrorResult(errorCode, message).ToErr<TValue>();
    }

    public static Result<ErrorResult, TValue> ToErr<TValue>(this ErrorResult error) where TValue : notnull
    {
        return Result<ErrorResult, TValue>.Err(error);
    }
}

internal readonly record struct ParserResult(
    short TemperatureTenths,
    ReadOnlyMemory<byte> RawUtf8StationName,
    ReadOnlyMemory<byte> RemainingRawPauload
);

internal sealed class JsonlRecordParser : IJsonlRecordParser
{
    // Worst-case JSON escape expansion is 6:1 (\u00XX -> 1 UTF-8 byte), so > 600 escaped bytes guarantees > 100 UTF-8 bytes.
    internal const int ParserMaxEscapedStationNameBytes = StationNameNormalizer.MaxByteLength * 6;




    // se assume that the rawPayload starts with optional whitespace tokens followed by an object
    private static bool TryParseSingleObject(
        ReadOnlySpan<byte> rawPayload,
        out string normalizedStationName,
        out short temperatureTenths)
    {
        normalizedStationName = string.Empty;
        temperatureTenths = 0;

        const int minValueBytes = 1;
        const int maxStationNameBytes = 100;


        var stationUtf8 = ReadOnlySpan<byte>.Empty;
        if (rawPayload.IsEmpty)
            return false;

        Span<byte> utf8UnescapeScratch = stackalloc byte[ParserMaxEscapedStationNameBytes];
        try
        {
            var reader = new Utf8JsonReader(rawPayload, isFinalBlock: true, state: default);

            // 1. '{'
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;

            // 2. "stationName": "..."
            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("stationName"u8))
                return false;


            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                return false;

            // keep the station name value on the stack for a while
            int stationNameBytesLength = reader.CopyString(utf8UnescapeScratch);
            if (stationNameBytesLength < minValueBytes || stationNameBytesLength > maxStationNameBytes)
                return false;


            // 3. "temperature": <number>
            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("temperature"u8))
                return false;

            if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
                return false;


            if (!TryParseTemperatureTenths(reader.ValueSpan, out short rawTemp))
                return false;


            // 4. '}' and no trailing data
            if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject)
                return false;

            normalizedStationName = NormalizeStationNameToCamelCase(utf8UnescapeScratch, stationNameBytesLength);
            temperatureTenths = rawTemp;

            return reader.BytesConsumed == rawPayload.Length;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string NormalizeStationNameToCamelCase(ReadOnlySpan<byte> utf8Buffer, int length)
    {
        ReadOnlySpan<byte> utf8StationName = utf8Buffer.Slice(0, length);

        // A valid 1..100-byte UTF-8 string produces at most 100 UTF-16 chars
        Span<char> charBuffer = stackalloc char[StationNameNormalizer.MaxByteLength];
        int charCount = 0;
        bool startOfWord = true;

        int i = 0;
        while (i < utf8StationName.Length)
        {
            System.Text.Rune.DecodeFromUtf8(utf8StationName.Slice(i), out System.Text.Rune rune, out int bytesConsumed);
            i += bytesConsumed;

            if (System.Text.Rune.IsLetter(rune))
            {
                rune = startOfWord
                    ? System.Text.Rune.ToUpperInvariant(rune)
                    : System.Text.Rune.ToLowerInvariant(rune);

                startOfWord = false;
            }
            else if (rune.Value != '\'' && rune.Value != '\u2019')
            {
                // Spaces, '.', '-', etc. start a new word; apostrophes ('s) stay inside the current word
                startOfWord = true;
            }

            charCount += rune.EncodeToUtf16(charBuffer.Slice(charCount));
        }

        return new string(charBuffer.Slice(0, charCount));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseTemperatureTenths(ReadOnlySpan<byte> raw, out short temperatureTenths)
    {
        const byte minus = (byte)'-';
        const byte dot = (byte)'.';

        temperatureTenths = 0;

        if (raw.IsEmpty)
            return false;

        int i = 0;
        bool isNegative = false;

        if (raw[i] == minus)
        {
            isNegative = true;
            i++;
        }

        // Remaining length must be either "d.d" (3 bytes) or "dd.d" (4 bytes)
        int remaining = raw.Length - i;
        if (remaining != 3 && remaining != 4)
            return false;

        int intPart;
        if (remaining == 3)
        {
            // d.d
            if (!TryParseDigit(raw[i], out int firstDigit) || raw[i + 1] != dot)
                return false;
            intPart = firstDigit;
            i += 2;
        }
        else
        {
            // dd.d (disallow leading zero like "01.2")
            if (
                !TryParseDigit(raw[i], out int firstDigit) || firstDigit == 0 ||
                !TryParseDigit(raw[i + 1], out int secondDigit) || raw[i + 2] != dot
            )
                return false;

            intPart = (firstDigit * 10) + secondDigit;
            i += 3;
        }


        if (!TryParseDigit(raw[i], out int frac))
            return false;

        int value = (intPart * 10) + frac;
        temperatureTenths = (short)(isNegative ? -value : value);
        return true;
    }

    // this attribute may not be necessary for such small method, byt placing it for clarity
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseDigit(byte b, out int digit)
    {
        const byte zero = (byte)'0';
        const byte nine = (byte)'9';


        if (b < zero || b > nine)
        {
            digit = 0;
            return false;
        }

        digit = b - zero;
        return true;
    }


    private static ReadOnlySpan<byte> Header => """
                                                {"stationName":"
                                                """u8; //  {"stationName":"

    private static ReadOnlySpan<byte> Separator => """
                                                   ","temperature":
                                                   """u8; // ,"temperature":

    private static ReadOnlySpan<byte> Footer => "}"u8;

    private bool TryConsume(ReadOnlySpan<byte> span, int startCursor, ReadOnlySpan<byte> pattern, out int nextCursor)
    {
        // this method will start reading the bytes of teh span starting with the startCursor index, and will consume the 'pattern'
        // will return true if the pattern was matched, and place nex cursor value in the nextCursor
        nextCursor = startCursor;
        if (span.Length - startCursor < pattern.Length)
            return false;
        for (int i = 0; i < pattern.Length; i++)
        {
            if (span[startCursor + i] != pattern[i])
            {
                return false;
            }

            // incrementing by one here instead of at one by the length of the pattern on success,
            // useful when troubleshooting,
            nextCursor++;
        }

        return true;
    }

    // we expect the initual " has been consumed
    // private bool TryParseStationName<T>(ReadOnlySpan<byte> span, int startCursor, ReadOnlySpan<byte> pattern, out int nextCursor, out string stationName)
    // {
    //     const int minBytes = 1;
    //     const int maxBytes = 100;
    //
    //     nextCursor = startCursor;
    //     stationName = string.Empty;
    //     Span<byte> rawResult = stackalloc byte[maxBytes];
    //
    //
    //     int i = 0;
    //     int outLen = 0;
    //
    //     while (i < span.Length)
    //     {
    //         // no more data?
    //         if (Rune.DecodeFromUtf8(span.Slice(i), out Rune rune, out int bytesConsumed) != OperationStatus.Done)
    //             return false;
    //         else
    //         {
    //             // JSON forbids unescaped control characters (< 0x20)
    //             if (rune.Value < 0x20)
    //                 return false;
    //
    //             if (rune.Value == '"')
    //             {
    //                 if (outLen < minBytes)
    //                     return false;
    //                 nextCursor = i + 1;
    //                 stationName = System.Text.Encoding.UTF8.GetString(rawResult.Slice(0, outLen));
    //                 return true;
    //             }
    //             else
    //             {
    //                 // Escape sequence '\...'
    //                 if (rune.Value == '\\')
    //                 {
    //                     i += bytesConsumed;
    //                     if (!TryDecodeJsonEscape(span, ref i, scratch, ref outLen, maxStationNameBytesLength))
    //                         return false;
    //                     continue;
    //                 }
    //             }
    //         }
    //
    //
    //         {
    //             if ()
    //         }
    //     }
    //
    //     try
    //     {
    //         var reader = new Utf8JsonReader(span.Slice(startCursor), isFinalBlock: true, state: default);
    //
    //         if (!reader.Read() || reader.TokenType != JsonTokenType.String)
    //             return false;
    //
    //         ReadOnlySpan<byte> utf8;
    //         Span<byte> scratch = stackalloc byte[ParserMaxEscapedStationNameBytes];
    //
    //         if (!reader.ValueIsEscaped)
    //         {
    //             utf8 = reader.ValueSpan;
    //         }
    //         else
    //         {
    //             if (reader.ValueSpan.Length > ParserMaxEscapedStationNameBytes)
    //                 return false;
    //
    //             int len = reader.CopyString(scratch);
    //             utf8 = scratch[..len];
    //         }
    //
    //         if (utf8.Length < minBytes || utf8.Length > maxBytes)
    //             return false;
    //
    //         nextCursor = (startCursor - 1) + (int)reader.BytesConsumed;
    //         stationName = System.Text.Encoding.UTF8.GetString(utf8);
    //         return true;
    //     }
    //     catch (JsonException)
    //     {
    //         return false;
    //     }
    // }


    // public Result<ErrorResult, ParserResult> ParseJsonlRecord(ReadOnlySpan<byte> span, long localIndex)
    // {
    //     // some defejnsive measures
    //     if (span.IsEmpty)
    //         return Results.CreateError<ParserResult>(ErrorCode.UnexpectedFailure, $"Buffer is null.");
    //     if (localIndex < 0 || localIndex >= span.Length)
    //         return Results.CreateError<ParserResult>(ErrorCode.UnexpectedFailure, $"Cursor out of the span boundary.");
    //
    //     var cursor = localIndex;
    //     var headerResult = TryParse(span, localIndex, Header);
    //     var stationResult = TryParse(span, headerResult.NextCursor, StationParser);
    //     var separatorResult = TryParse(span, stationResult.NextCursor, Separator);
    //     var readingResult = TryParse(span, separatorResult.NextCursor, ReadingParser);
    //     var footerResult = TryParse(span, readingResult.NextCursor, Footer);
    // }


    public Result<AggregationError, Unit> TryParseLine(
        ReadOnlySpan<byte> utf8Line,
        Span<byte> unescapeScratch,
        long lineNumber,
        out ReadOnlySpan<byte> utf8StationName,
        out short temperatureTenths)
    {
        utf8StationName = ReadOnlySpan<byte>.Empty;
        temperatureTenths = 0;

        if (utf8Line.IsEmpty)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.ParserMalformedJson,
                "Empty or blank line is not allowed.",
                lineNumber));
        }

        if (unescapeScratch.Length < ParserMaxEscapedStationNameBytes)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                $"Unescape scratch buffer must be at least {ParserMaxEscapedStationNameBytes} bytes.",
                lineNumber));
        }

        // Assumption 002: strict compact schema with fixed key order and zero redundant structural whitespace.
        if (!utf8Line.StartsWith("{\"stationName\":\""u8))
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.ParserMalformedJson,
                "Line must match compact JSON object '{\"stationName\":\"...\",\"temperature\":...}'.",
                lineNumber));
        }

        try
        {
            // Parse raw UTF-8 bytes in a single pass with zero heap allocations.
            var reader = new Utf8JsonReader(utf8Line, isFinalBlock: true, state: default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "Line must contain a JSON object.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("stationName"u8))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "First JSON property must be 'stationName'.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "'stationName' must be a JSON string.",
                    lineNumber));
            }

            ReadOnlySpan<byte> stationUtf8;
            if (!reader.ValueIsEscaped)
            {
                stationUtf8 = reader.ValueSpan;
            }
            else
            {
                if (reader.ValueSpan.Length > ParserMaxEscapedStationNameBytes)
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.ParserInvalidStationName,
                        $"Station name exceeds maximum length of {StationNameNormalizer.MaxByteLength} UTF-8 bytes.",
                        lineNumber));
                }

                int unescapedLength = reader.CopyString(unescapeScratch);
                stationUtf8 = unescapeScratch[..unescapedLength];
            }

            // Require exact ',"temperature":' immediately after the closing quote of stationName with zero whitespace.
            int afterStation = (int)reader.BytesConsumed;
            ReadOnlySpan<byte> temperatureDelimiter = ",\"temperature\":"u8;
            if (!utf8Line[afterStation..].StartsWith(temperatureDelimiter))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "Expected compact ',\"temperature\":' immediately after 'stationName'.",
                    lineNumber));
            }

            int tempStart = afterStation + temperatureDelimiter.Length;
            if (tempStart >= utf8Line.Length ||
                (utf8Line[tempStart] != (byte)'-' && (uint)(utf8Line[tempStart] - (byte)'0') > 9u))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "'temperature' must immediately follow ':' as a JSON number.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("temperature"u8))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "Second JSON property must be 'temperature'.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "'temperature' must be a JSON number.",
                    lineNumber));
            }

            // Require exact single closing '}' at end of line with zero trailing whitespace or extra properties.
            int afterTemp = (int)reader.BytesConsumed;
            if (afterTemp != utf8Line.Length - 1 || utf8Line[afterTemp] != (byte)'}')
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "Expected compact closing '}' immediately after 'temperature'.",
                    lineNumber));
            }

            ReadOnlySpan<byte> tempSpan = reader.ValueSpan;

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserMalformedJson,
                    "Malformed JSON object termination.",
                    lineNumber));
            }

            // Unsigned range check enforces 1..100 UTF-8 bytes after unescaping.
            if ((uint)(stationUtf8.Length - StationNameNormalizer.MinByteLength) >
                StationNameNormalizer.MaxByteLength - StationNameNormalizer.MinByteLength)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserInvalidStationName,
                    $"Station name UTF-8 byte length ({stationUtf8.Length}) must be between {StationNameNormalizer.MinByteLength} and {StationNameNormalizer.MaxByteLength} bytes.",
                    lineNumber));
            }

            // Decode raw UTF-8 number bytes straight to integer tenths (avoids float/double drift).
            if (!Measurements.TryParseTenths(tempSpan, out temperatureTenths))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.ParserInvalidTemperature,
                    "Temperature must be in [-99.9, 99.9] with one fractional digit.",
                    lineNumber));
            }

            utf8StationName = stationUtf8;
            return Result<AggregationError, Unit>.Ok(Unit.Value);
        }
        catch (JsonException)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.ParserMalformedJson,
                "Malformed JSON object.",
                lineNumber));
        }
    }

    private static bool TryDecodeJsonEscape(
        ReadOnlySpan<byte> span,
        ref int i,
        Span<byte> scratch,
        ref int outLen,
        int maxBytes)
    {
        if (i >= span.Length)
            return false;

        byte esc = span[i++];
        byte? simple = esc switch
        {
            (byte)'"' => (byte)'"',
            (byte)'\\' => (byte)'\\',
            (byte)'/' => (byte)'/',
            (byte)'b' => (byte)'\b',
            (byte)'f' => (byte)'\f',
            (byte)'n' => (byte)'\n',
            (byte)'r' => (byte)'\r',
            (byte)'t' => (byte)'\t',
            _ => null
        };

        if (simple is byte singleByte)
        {
            if (outLen >= maxBytes)
                return false;

            scratch[outLen++] = singleByte;
            return true;
        }

        if (esc != (byte)'u' || i + 4 > span.Length)
            return false;

        if (!TryParseHex4(span.Slice(i, 4), out ushort codeUnit))
            return false;
        i += 4;

        System.Text.Rune rune;
        if (char.IsHighSurrogate((char)codeUnit))
        {
            if (i + 6 > span.Length || span[i] != (byte)'\\' || span[i + 1] != (byte)'u')
                return false;

            if (!TryParseHex4(span.Slice(i + 2, 4), out ushort lowSurrogate) ||
                !char.IsLowSurrogate((char)lowSurrogate))
                return false;

            i += 6;
            rune = new System.Text.Rune((char)codeUnit, (char)lowSurrogate);
        }
        else if (char.IsLowSurrogate((char)codeUnit))
        {
            return false;
        }
        else
        {
            rune = new System.Text.Rune(codeUnit);
        }

        if (outLen + rune.Utf8SequenceLength > maxBytes)
            return false;

        outLen += rune.EncodeToUtf8(scratch.Slice(outLen));
        return true;
    }

    private static bool TryParseHex4(ReadOnlySpan<byte> hex, out ushort value)
    {
        value = 0;
        for (int j = 0; j < 4; j++)
        {
            byte c = hex[j];
            int digit = c switch
            {
                >= (byte)'0' and <= (byte)'9' => c - '0',
                >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
                _ => -1
            };
            if (digit < 0)
                return false;

            value = (ushort)((value << 4) | digit);
        }

        return true;
    }
}
