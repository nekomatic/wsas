using System.Text.Json;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Math;
using WSAS.Core.Internal.Normalization;

namespace WSAS.Core.Internal.Parsing;

internal sealed class JsonlRecordParser : IJsonlRecordParser
{
    // Worst-case JSON escape expansion is 6:1 (\u00XX -> 1 UTF-8 byte), so > 600 escaped bytes guarantees > 100 UTF-8 bytes.
    internal const int MaxEscapedStationNameBytes = StationNameNormalizer.MaxByteLength * 6;

    internal JsonlRecordParser()
    {
    }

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
                AggregationErrorCode.MalformedJson,
                "Empty or blank line is not allowed.",
                lineNumber));
        }

        if (unescapeScratch.Length < MaxEscapedStationNameBytes)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                $"Unescape scratch buffer must be at least {MaxEscapedStationNameBytes} bytes.",
                lineNumber));
        }

        // Assumption 002: strict compact schema with fixed key order and zero redundant structural whitespace.
        if (!utf8Line.StartsWith("{\"stationName\":\""u8))
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.MalformedJson,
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
                    AggregationErrorCode.MalformedJson,
                    "Line must contain a JSON object.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("stationName"u8))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "First JSON property must be 'stationName'.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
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
                if (reader.ValueSpan.Length > MaxEscapedStationNameBytes)
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.InvalidStationName,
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
                    AggregationErrorCode.MalformedJson,
                    "Expected compact ',\"temperature\":' immediately after 'stationName'.",
                    lineNumber));
            }

            int tempStart = afterStation + temperatureDelimiter.Length;
            if (tempStart >= utf8Line.Length ||
                (utf8Line[tempStart] != (byte)'-' && (uint)(utf8Line[tempStart] - (byte)'0') > 9u))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "'temperature' must immediately follow ':' as a JSON number.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("temperature"u8))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Second JSON property must be 'temperature'.",
                    lineNumber));
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "'temperature' must be a JSON number.",
                    lineNumber));
            }

            // Require exact single closing '}' at end of line with zero trailing whitespace or extra properties.
            int afterTemp = (int)reader.BytesConsumed;
            if (afterTemp != utf8Line.Length - 1 || utf8Line[afterTemp] != (byte)'}')
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Expected compact closing '}' immediately after 'temperature'.",
                    lineNumber));
            }

            ReadOnlySpan<byte> tempSpan = reader.ValueSpan;

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject || reader.Read())
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Malformed JSON object termination.",
                    lineNumber));
            }

            // Unsigned range check enforces 1..100 UTF-8 bytes after unescaping.
            if ((uint)(stationUtf8.Length - StationNameNormalizer.MinByteLength) >
                (uint)(StationNameNormalizer.MaxByteLength - StationNameNormalizer.MinByteLength))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.InvalidStationName,
                    $"Station name UTF-8 byte length ({stationUtf8.Length}) must be between {StationNameNormalizer.MinByteLength} and {StationNameNormalizer.MaxByteLength} bytes.",
                    lineNumber));
            }

            // Decode raw UTF-8 number bytes straight to integer tenths (avoids float/double drift).
            if (!TemperatureMath.TryParseTenths(tempSpan, out temperatureTenths))
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.InvalidTemperature,
                    "Temperature must be in [-99.9, 99.9] with one fractional digit.",
                    lineNumber));
            }

            utf8StationName = stationUtf8;
            return Result<AggregationError, Unit>.Ok(Unit.Value);
        }
        catch (JsonException)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.MalformedJson,
                "Malformed JSON object.",
                lineNumber));
        }
    }
}
