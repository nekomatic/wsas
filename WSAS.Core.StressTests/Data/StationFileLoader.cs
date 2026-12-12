using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace WSAS.Core.StressTests.Data;

internal static class StationFileLoader
{
    private const int MinStationUtf8Bytes = 1;
    private const int MaxStationUtf8Bytes = 100;

    private static readonly byte[] PrefixStartBytes = "{\"stationName\":\""u8.ToArray();
    private static readonly byte[] PrefixEndBytes = "\",\"temperature\":"u8.ToArray();

    /// <summary>
    /// Reads all non-empty raw station lines from <paramref name="filePath"/>, validates the
    /// assessment UTF-8 byte length constraint (1..100 bytes), and pre-encodes each entry into
    /// its reusable UTF-8 JSONL prefix: <c>{"stationName":"&lt;raw-utf8&gt;","temperature":</c>.
    /// </summary>
    public static bool TryLoadPreEncodedPrefixes(
        string filePath,
        out byte[][] encodedPrefixes,
        out string? errorMessage)
    {
        encodedPrefixes = [];
        errorMessage = null;

        if (!File.Exists(filePath))
        {
            errorMessage = $"Stations file not found: '{filePath}'.";
            return false;
        }

        List<byte[]> prefixes = [];
        int lineNumber = 0;

        try
        {
            foreach (string rawLine in File.ReadLines(filePath, Encoding.UTF8))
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
                        $"Invalid station name at line {lineNumber} in '{filePath}': UTF-8 byte length {utf8ByteCount} is outside [{MinStationUtf8Bytes}, {MaxStationUtf8Bytes}].";
                    return false;
                }

                ReadOnlySpan<byte> jsonEscapedStation = JsonEncodedText
                    .Encode(rawLine, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)
                    .EncodedUtf8Bytes;

                byte[] prefix = new byte[PrefixStartBytes.Length + jsonEscapedStation.Length + PrefixEndBytes.Length];
                PrefixStartBytes.CopyTo(prefix, 0);
                jsonEscapedStation.CopyTo(prefix.AsSpan(PrefixStartBytes.Length));
                PrefixEndBytes.CopyTo(prefix, PrefixStartBytes.Length + jsonEscapedStation.Length);

                prefixes.Add(prefix);
            }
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

        if (prefixes.Count == 0)
        {
            errorMessage = $"Stations file '{filePath}' contains no non-empty station entries.";
            return false;
        }

        encodedPrefixes = [.. prefixes];
        return true;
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
}
