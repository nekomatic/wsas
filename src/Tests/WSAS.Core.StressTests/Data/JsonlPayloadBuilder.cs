using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WSAS.Core.StressTests.Data;

/// <summary>
/// Readable, culture-invariant UTF-8 JSONL measurement payload builder for stress generation.
/// Pre-encodes station prefixes and temperature suffixes so hot-loop chunk filling remains zero-allocation.
/// </summary>
internal static class JsonlPayloadBuilder
{
    private static readonly byte[] PrefixStartBytes = "{\"stationName\":\""u8.ToArray();
    private static readonly byte[] PrefixEndBytes = "\",\"temperature\":"u8.ToArray();

    /// <summary>
    /// Encodes a single station name into its reusable UTF-8 JSONL prefix:
    /// <c>{"stationName":"&lt;escaped-utf8&gt;","temperature":</c>.
    /// </summary>
    public static byte[] EncodeStationPrefixUtf8(string rawStationName)
    {
        ReadOnlySpan<byte> escapedName = JsonEncodedText
            .Encode(rawStationName, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)
            .EncodedUtf8Bytes;

        byte[] prefix = new byte[PrefixStartBytes.Length + escapedName.Length + PrefixEndBytes.Length];
        PrefixStartBytes.CopyTo(prefix, 0);
        escapedName.CopyTo(prefix.AsSpan(PrefixStartBytes.Length));
        PrefixEndBytes.CopyTo(prefix, PrefixStartBytes.Length + escapedName.Length);
        return prefix;
    }

    /// <summary>
    /// Builds a lookup table of UTF-8 temperature suffixes (<c>&lt;temp&gt;}\n</c>) across
    /// [<paramref name="minTenths"/>, <paramref name="maxTenths"/>] with mandatory 1 fractional digit.
    /// </summary>
    public static byte[][] BuildTemperatureSuffixTable(int minTenths, int maxTenths)
    {
        byte[][] table = new byte[maxTenths - minTenths + 1][];
        for (int tenths = minTenths; tenths <= maxTenths; tenths++)
        {
            double temperature = tenths / 10.0;
            string formatted = string.Create(CultureInfo.InvariantCulture, $"{temperature:0.0}}}\n");
            table[tenths - minTenths] = Encoding.UTF8.GetBytes(formatted);
        }

        return table;
    }

    /// <summary>
    /// Copies a complete JSONL measurement (<paramref name="stationPrefix"/> + <paramref name="temperatureSuffix"/>)
    /// into <paramref name="destination"/> and returns the number of UTF-8 bytes written.
    /// </summary>
    public static int WriteMeasurement(
        Span<byte> destination,
        ReadOnlySpan<byte> stationPrefix,
        ReadOnlySpan<byte> temperatureSuffix)
    {
        stationPrefix.CopyTo(destination);
        temperatureSuffix.CopyTo(destination.Slice(stationPrefix.Length));
        return stationPrefix.Length + temperatureSuffix.Length;
    }
}
