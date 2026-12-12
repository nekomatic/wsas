using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WSAS.Client.Data;

internal static class JsonlMeasurementEncoder
{
    public const int MinTemperatureTenths = -999;
    public const int MaxTemperatureTenths = 999;

    private static readonly byte[] RecordPrefix = "{\"stationName\":"u8.ToArray();
    private static readonly byte[] TemperatureKey = ",\"temperature\":"u8.ToArray();
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
        SkipValidation = false
    };

    public static byte[][] BuildStationPrefixTable(IReadOnlyList<string> stationNames)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using var writer = new Utf8JsonWriter(buffer, WriterOptions);

        var prefixes = new byte[stationNames.Count][];
        for (int i = 0; i < stationNames.Count; i++)
        {
            prefixes[i] = EncodeStationPrefix(stationNames[i], buffer, writer);
        }

        return prefixes;
    }

    public static byte[][] BuildTemperatureSuffixTable()
    {
        int count = MaxTemperatureTenths - MinTemperatureTenths + 1;
        var table = new byte[count][];
        Span<byte> scratch = stackalloc byte[8];

        for (int tenths = MinTemperatureTenths; tenths <= MaxTemperatureTenths; tenths++)
        {
            int len = FormatTemperatureSuffix(tenths, scratch);
            table[tenths - MinTemperatureTenths] = scratch[..len].ToArray();
        }

        return table;
    }

    public static int WriteRecord(Span<byte> destination, ReadOnlySpan<byte> stationPrefix, ReadOnlySpan<byte> temperatureSuffix)
    {
        stationPrefix.CopyTo(destination);
        temperatureSuffix.CopyTo(destination[stationPrefix.Length..]);
        return stationPrefix.Length + temperatureSuffix.Length;
    }

    private static byte[] EncodeStationPrefix(string stationName, ArrayBufferWriter<byte> buffer, Utf8JsonWriter writer)
    {
        buffer.Clear();
        buffer.Write(RecordPrefix);

        writer.Reset(buffer);
        writer.WriteStringValue(stationName);
        writer.Flush();

        buffer.Write(TemperatureKey);
        return buffer.WrittenSpan.ToArray();
    }

    private static int FormatTemperatureSuffix(int tenths, Span<byte> destination)
    {
        int pos = 0;
        int abs = tenths;
        if (tenths < 0)
        {
            destination[pos++] = (byte)'-';
            abs = -tenths;
        }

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
        destination[pos++] = (byte)'}';
        destination[pos++] = (byte)'\n';
        return pos;
    }
}
