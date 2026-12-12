using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WSAS.Client.Configuration;

internal sealed class RawMeasurementCountConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        // ReSharper disable once SwitchExpressionHandlesSomeKnownEnumValuesWithExceptionInDefault
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.TryGetInt64(out long raw)
                ? raw.ToString(CultureInfo.InvariantCulture)
                : throw new JsonException("JSON property 'measurements' must be a 64-bit integer or a string such as '10k' or '5m'."),
            _ => throw new JsonException("JSON property 'measurements' must be a 64-bit integer or a string such as '10k' or '5m'.")
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
            writer.WriteNullValue();
        else
            writer.WriteStringValue(value);
    }
}
