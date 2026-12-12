namespace WSAS.Core.StressTests.Data;

/// <summary>
/// Zero-allocation chunked JSONL measurement generator producing randomized Assumption 002 records:
/// <c>{"stationName":"&lt;raw-utf8&gt;","temperature":&lt;temp&gt;}\n</c>
/// with temperatures uniformly distributed across [-99.9, 99.9] (mandatory 1 fractional digit).
/// </summary>
internal sealed class JsonlMeasurementChunkGenerator
{
    private const int MinTenths = -999;
    private const int MaxTenths = 999;

    private static readonly byte[][] TemperatureSuffixes =
        JsonlPayloadBuilder.BuildTemperatureSuffixTable(MinTenths, MaxTenths);

    private readonly byte[][] _stationPrefixes;
    private readonly Random _random;

    public JsonlMeasurementChunkGenerator(byte[][] sampledStationPrefixes, Random random)
    {
        _stationPrefixes = sampledStationPrefixes;
        _random = random;
    }

    /// <summary>
    /// Fills <paramref name="destination"/> with as many complete randomized JSONL items as fit,
    /// decrementing <paramref name="remainingItems"/> and accumulating full UTF-8 wire bytes
    /// (including trailing '\n') in <paramref name="chunkItemBytes"/>.
    /// </summary>
    public int FillChunk(Span<byte> destination, ref long remainingItems, out long chunkItemBytes)
    {
        int offset = 0;
        long bytesWritten = 0;
        byte[][] prefixes = _stationPrefixes;
        byte[][] suffixes = TemperatureSuffixes;
        Random random = _random;

        while (remainingItems > 0)
        {
            byte[] prefix = prefixes[random.Next(prefixes.Length)];
            byte[] suffix = suffixes[random.Next(suffixes.Length)];
            int itemLength = prefix.Length + suffix.Length;

            if (offset + itemLength > destination.Length)
            {
                break;
            }

            offset += JsonlPayloadBuilder.WriteMeasurement(destination.Slice(offset), prefix, suffix);
            bytesWritten += itemLength;
            remainingItems--;
        }

        chunkItemBytes = bytesWritten;
        return offset;
    }
}
