using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace WSAS.Client.Data;

internal static class BakedStationsLoader
{
    private const string EmbeddedResourceName = "WSASClient.Data.stations.txt";
    public const int MinStationUtf8Bytes = 1;
    public const int MaxStationUtf8Bytes = 100;

    public static bool TryLoad(out string[] stations, [MaybeNullWhen(true)] out string errorMessage)
    {
        stations = [];
        errorMessage = null!;

        using Stream? stream = typeof(BakedStationsLoader).Assembly.GetManifestResourceStream(EmbeddedResourceName);
        if (stream is null)
        {
            errorMessage = $"Embedded stations resource '{EmbeddedResourceName}' was not found in the build.";
            return false;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var loaded = new List<string>(640);
        int lineNumber = 0;

        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (line.Length == 0)
                continue;

            int utf8Bytes = Encoding.UTF8.GetByteCount(line);
            if (utf8Bytes < MinStationUtf8Bytes || utf8Bytes > MaxStationUtf8Bytes)
            {
                errorMessage = $"Embedded station on line {lineNumber} has {utf8Bytes} UTF-8 bytes (expected {MinStationUtf8Bytes}..{MaxStationUtf8Bytes}).";
                return false;
            }

            loaded.Add(line);
        }

        if (loaded.Count == 0)
        {
            errorMessage = $"Embedded stations resource '{EmbeddedResourceName}' contains zero station entries.";
            return false;
        }

        stations = [.. loaded];
        return true;
    }
}
