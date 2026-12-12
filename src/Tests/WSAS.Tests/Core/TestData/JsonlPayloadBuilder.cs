using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WSAS.Tests.Core.TestData;

/// <summary>
/// Deterministic culture-invariant JSONL record builder for unit and lifecycle tests.
/// </summary>
internal static class JsonlPayloadBuilder
{
    public static string Measurement(string stationName, double temperature)
    {
        string encodedName = EncodeStationName(stationName);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"stationName\":\"{encodedName}\",\"temperature\":{temperature:0.0}}}");
    }

    public static string MeasurementLine(string stationName, double temperature, string eol = "\n")
        => Measurement(stationName, temperature) + eol;

    public static byte[] MeasurementLineUtf8(string stationName, double temperature, string eol = "\n")
        => Encoding.UTF8.GetBytes(MeasurementLine(stationName, temperature, eol));

    public static void AppendMeasurement(StringBuilder sb, string stationName, double temperature, string eol = "\n")
    {
        sb.Append(Measurement(stationName, temperature));
        sb.Append(eol);
    }

    public static string Measurements(
        IEnumerable<(string StationName, double Temperature)> records,
        bool trailingNewline = true,
        string eol = "\n")
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach ((string stationName, double temperature) in records)
        {
            if (!first)
            {
                sb.Append(eol);
            }

            sb.Append(Measurement(stationName, temperature));
            first = false;
        }

        if (trailingNewline && !first)
        {
            sb.Append(eol);
        }

        return sb.ToString();
    }

    public static string Aggregate(string stationName, double min, double mean, double max)
    {
        string encodedName = EncodeStationName(stationName);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"stationName\":\"{encodedName}\",\"min\":{min:0.0},\"mean\":{mean:0.0},\"max\":{max:0.0}}}");
    }

    public static string AggregateLine(string stationName, double min, double mean, double max, string eol = "\n")
        => Aggregate(stationName, min, mean, max) + eol;

    private static string EncodeStationName(string stationName)
        => JsonEncodedText.Encode(stationName, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).Value;
}
