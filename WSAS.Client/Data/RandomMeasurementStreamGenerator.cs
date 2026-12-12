namespace WSAS.Client.Data;

/// <summary>
/// Continuously generates randomized Assumption 002 JSONL measurement records in chunked slices
/// while holding O(1) streaming memory regardless of total measurement count.
/// </summary>
internal sealed class RandomMeasurementStreamGenerator
{
    private static readonly byte[][] TemperatureSuffixes = JsonlMeasurementEncoder.BuildTemperatureSuffixTable();

    private readonly byte[][] _stationPrefixes;
    private readonly Random _random;
    private long _remaining;

    public RandomMeasurementStreamGenerator(IReadOnlyList<string> stationNames, long totalMeasurements, Random random)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(totalMeasurements, 0L);
        if (stationNames.Count == 0)
            throw new ArgumentException("At least one station name is required.", nameof(stationNames));

        _stationPrefixes = JsonlMeasurementEncoder.BuildStationPrefixTable(stationNames);
        _remaining = totalMeasurements;
        _random = random;
    }

    public long RemainingMeasurements => _remaining;

    public bool HasMore => _remaining > 0;

    public int WriteNextChunk(Span<byte> destination)
    {
        int offset = 0;
        byte[][] prefixes = _stationPrefixes;
        byte[][] suffixes = TemperatureSuffixes;
        Random random = _random;

        while (_remaining > 0)
        {
            byte[] prefix = prefixes[random.Next(prefixes.Length)];
            byte[] suffix = suffixes[random.Next(suffixes.Length)];
            int recordLength = prefix.Length + suffix.Length;

            if (offset + recordLength > destination.Length)
            {
                if (offset == 0)
                {
                    throw new InvalidOperationException(
                        $"Chunk buffer ({destination.Length} bytes) is smaller than a single record ({recordLength} bytes).");
                }

                break;
            }

            offset += JsonlMeasurementEncoder.WriteRecord(destination[offset..], prefix, suffix);
            _remaining--;
        }

        return offset;
    }
}
