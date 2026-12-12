using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace WSAS.Core.StressTests.Data;

internal static class StationFileLoader
{
    private const string EmbeddedStationsResourceName = "WSAS.Core.StressTests.Data.stations.txt";

    private const int MinStationUtf8Bytes = 1;
    private const int MaxStationUtf8Bytes = 100;

    /// <summary>
    /// Loads all non-empty raw station lines from the baked-in embedded <c>stations.txt</c> resource,
    /// validates the 1..100 UTF-8 byte constraint, and pre-encodes each entry via <see cref="JsonlPayloadBuilder"/>.
    /// </summary>
    public static bool TryLoadBakedInPreEncodedPrefixes(
        out byte[][] encodedPrefixes,
        [MaybeNullWhen(true)] out string errorMessage)
    {
        encodedPrefixes = [];
        errorMessage = null!;

        using Stream? stream = typeof(StationFileLoader).Assembly
            .GetManifestResourceStream(EmbeddedStationsResourceName);
        if (stream is null)
        {
            errorMessage = $"Embedded stations resource '{EmbeddedStationsResourceName}' was not found.";
            return false;
        }

        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return TryLoadLines(ReadAllLines(reader), "embedded stations.txt", out encodedPrefixes, out errorMessage);
    }

    /// <summary>
    /// Reads all non-empty raw station lines from <paramref name="filePath"/>, validates the
    /// assessment UTF-8 byte length constraint (1..100 bytes), and pre-encodes each entry via
    /// <see cref="JsonlPayloadBuilder"/>.
    /// </summary>
    public static bool TryLoadPreEncodedPrefixes(
        string filePath,
        out byte[][] encodedPrefixes,
        [MaybeNullWhen(true)] out string errorMessage)
    {
        encodedPrefixes = [];
        errorMessage = null!;

        if (!File.Exists(filePath))
        {
            errorMessage = $"Stations file not found: '{filePath}'.";
            return false;
        }

        try
        {
            return TryLoadLines(File.ReadLines(filePath, Encoding.UTF8), $"'{filePath}'", out encodedPrefixes, out errorMessage);
        }
        catch (IOException ex)
        {
            errorMessage = $"Failed to read stations file '{filePath}': {ex.Message}";
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            errorMessage = $"Access denied reading stations file '{filePath}': {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Selects <paramref name="count"/> distinct raw station prefixes uniformly at random
    /// without replacement using a partial Fisher-Yates shuffle.
    /// </summary>
    public static byte[][] SampleWithoutReplacement(byte[][] allPrefixes, int count, Random random)
    {
        int total = allPrefixes.Length;
        int[] indices = new int[total];
        for (int i = 0; i < total; i++)
        {
            indices[i] = i;
        }

        byte[][] sampled = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            int swapIndex = random.Next(i, total);
            (indices[i], indices[swapIndex]) = (indices[swapIndex], indices[i]);
            sampled[i] = allPrefixes[indices[i]];
        }

        return sampled;
    }

    private static bool TryLoadLines(
        IEnumerable<string> rawLines,
        string sourceLabel,
        out byte[][] encodedPrefixes,
        [MaybeNullWhen(true)] out string errorMessage)
    {
        encodedPrefixes = [];
        errorMessage = null!;

        List<byte[]> prefixes = [];
        int lineNumber = 0;

        foreach (string rawLine in rawLines)
        {
            lineNumber++;
            if (rawLine.Length == 0)
            {
                continue;
            }

            int utf8ByteCount = Encoding.UTF8.GetByteCount(rawLine);
            if (utf8ByteCount is < MinStationUtf8Bytes or > MaxStationUtf8Bytes)
            {
                errorMessage =
                    $"Invalid station name at line {lineNumber} in {sourceLabel}: UTF-8 byte length {utf8ByteCount} is outside [{MinStationUtf8Bytes}, {MaxStationUtf8Bytes}].";
                return false;
            }

            prefixes.Add(JsonlPayloadBuilder.EncodeStationPrefixUtf8(rawLine));
        }

        if (prefixes.Count == 0)
        {
            errorMessage = $"Stations source {sourceLabel} contains no non-empty station entries.";
            return false;
        }

        encodedPrefixes = [.. prefixes];
        return true;
    }

    private static IEnumerable<string> ReadAllLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }
}
