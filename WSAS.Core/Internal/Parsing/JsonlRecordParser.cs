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

            bool hasStation = false;
            bool hasTemperature = false;
            ReadOnlySpan<byte> stationUtf8 = ReadOnlySpan<byte>.Empty;

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.PropertyName)
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.MalformedJson,
                        "Expected JSON property name.",
                        lineNumber));
                }

                if (reader.ValueTextEquals("stationName"u8))
                {
                    if (hasStation)
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.MalformedJson,
                            "Duplicate 'stationName' property.",
                            lineNumber));
                    }

                    if (!reader.Read() || reader.TokenType != JsonTokenType.String)
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.MalformedJson,
                            "'stationName' must be a JSON string.",
                            lineNumber));
                    }

                    // Zero-copy slice when unescaped; copy into stack scratch only when JSON escapes exist.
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

                    // Unsigned range check enforces 1..100 UTF-8 bytes after unescaping.
                    if ((uint)(stationUtf8.Length - StationNameNormalizer.MinByteLength) >
                        (uint)(StationNameNormalizer.MaxByteLength - StationNameNormalizer.MinByteLength))
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.InvalidStationName,
                            $"Station name UTF-8 byte length ({stationUtf8.Length}) must be between {StationNameNormalizer.MinByteLength} and {StationNameNormalizer.MaxByteLength} bytes.",
                            lineNumber));
                    }

                    hasStation = true;
                }
                else if (reader.ValueTextEquals("temperature"u8))
                {
                    if (hasTemperature)
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.MalformedJson,
                            "Duplicate 'temperature' property.",
                            lineNumber));
                    }

                    if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.MalformedJson,
                            "'temperature' must be a JSON number.",
                            lineNumber));
                    }

                    // Decode raw UTF-8 number bytes straight to integer tenths (avoids float/double drift).
                    if (!TemperatureMath.TryParseTenths(reader.ValueSpan, out temperatureTenths))
                    {
                        return Result<AggregationError, Unit>.Err(new AggregationError(
                            AggregationErrorCode.InvalidTemperature,
                            "Temperature must be in [-99.9, 99.9] with at most one fractional digit.",
                            lineNumber));
                    }

                    hasTemperature = true;
                }
                else
                {
                    return Result<AggregationError, Unit>.Err(new AggregationError(
                        AggregationErrorCode.MalformedJson,
                        "Unexpected property in measurement JSON object.",
                        lineNumber));
                }
            }

            if (reader.TokenType != JsonTokenType.EndObject)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Unterminated JSON object.",
                    lineNumber));
            }

            // Reject extra trailing tokens on the same line (e.g. concatenated JSON objects).
            if (reader.Read())
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Unexpected trailing tokens after JSON object.",
                    lineNumber));
            }

            if (!hasStation || !hasTemperature)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.MalformedJson,
                    "Measurement JSON object must contain both 'stationName' and 'temperature'.",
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
