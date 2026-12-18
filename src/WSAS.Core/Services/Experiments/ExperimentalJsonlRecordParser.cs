using System.Text.Json;
using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal static class ExperimentalJsonlRecordParser
{
    public static Result<PipelineError, RawRecordSlices> Parse(ReadOnlySpan<byte> rawLine, long lineNumber)
    {
        if (rawLine.IsEmpty)
        {
            return PipelineResult.MalformedJson<RawRecordSlices>("JSONL line cannot be empty.", lineNumber);
        }

        try
        {
            var reader = new Utf8JsonReader(rawLine, isFinalBlock: true, state: default);

            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return PipelineResult.MalformedJson<RawRecordSlices>("Line must start with a JSON object.", lineNumber);
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("stationName"u8))
            {
                return PipelineResult.MalformedJson<RawRecordSlices>("First property must be 'stationName'.", lineNumber);
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
                return PipelineResult.InvalidStationName<RawRecordSlices>("'stationName' must be a JSON string.", lineNumber);
            }

            int rawStationLength = reader.ValueSpan.Length;
            bool stationIsEscaped = reader.ValueIsEscaped;
            int maxAllowedRawLength = stationIsEscaped
                ? PipelineConstants.MaxRawEscapedStationNameBytes
                : PipelineConstants.MaxStationNameBytes;

            if (rawStationLength < PipelineConstants.MinStationNameBytes || rawStationLength > maxAllowedRawLength)
            {
                return PipelineResult.InvalidStationName<RawRecordSlices>(
                    $"Raw 'stationName' length must be between {PipelineConstants.MinStationNameBytes} and {maxAllowedRawLength} bytes.",
                    lineNumber);
            }

            // TokenStartIndex points to the opening '"' quote; ValueSpan starts immediately after it.
            var stationSlice = new ByteSlice((int)reader.TokenStartIndex + 1, rawStationLength);

            if (!reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("temperature"u8))
            {
                return PipelineResult.MalformedJson<RawRecordSlices>("Second property must be 'temperature'.", lineNumber);
            }

            if (!reader.Read() || reader.TokenType != JsonTokenType.Number)
            {
                return PipelineResult.InvalidTemperature<RawRecordSlices>("'temperature' must be a JSON number.", lineNumber);
            }

            var temperatureSlice = new ByteSlice((int)reader.TokenStartIndex, reader.ValueSpan.Length);

            if (!reader.Read() || reader.TokenType != JsonTokenType.EndObject)
            {
                return PipelineResult.MalformedJson<RawRecordSlices>("JSON object must end immediately after 'temperature'.", lineNumber);
            }

            if (reader.BytesConsumed != rawLine.Length)
            {
                return PipelineResult.MalformedJson<RawRecordSlices>("Unexpected trailing data after JSON object.", lineNumber);
            }

            return PipelineResult.Ok(new RawRecordSlices(stationSlice, stationIsEscaped, temperatureSlice));
        }
        catch (JsonException ex)
        {
            return PipelineResult.MalformedJson<RawRecordSlices>($"Malformed JSON object: {ex.Message}", lineNumber);
        }
    }
}
