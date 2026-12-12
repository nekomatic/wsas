using System.Globalization;
using System.Text;
using System.Text.Json;
using WSAS.Client.Data;

namespace WSAS.Client.Tests.Data;

[TestClass]
public sealed class RandomMeasurementStreamGeneratorTests
{
    [TestMethod(DisplayName = "Loads all 636 baked-in station entries within valid 1 to 100 UTF-8 byte lengths.")]
    public void TryLoad_BakedStationsResource_LoadsAllValidEntries()
    {
        bool ok = BakedStationsLoader.TryLoad(out string[] stations, out string? error);

        Assert.IsTrue(ok, error);
        Assert.AreEqual(636, stations.Length);
        foreach (string station in stations)
        {
            int utf8Bytes = Encoding.UTF8.GetByteCount(station);
            Assert.IsGreaterThanOrEqualTo(BakedStationsLoader.MinStationUtf8Bytes, utf8Bytes);
            Assert.IsLessThanOrEqualTo(BakedStationsLoader.MaxStationUtf8Bytes, utf8Bytes);
        }
    }

    [TestMethod(DisplayName = "Streams exact measurement count across multiple chunks with valid JSONL wire format.")]
    public void WriteNextChunk_MultiChunkStream_ProducesExactValidJsonlLines()
    {
        Assert.IsTrue(BakedStationsLoader.TryLoad(out string[] stations, out _));
        const long totalMeasurements = 500;
        var generator = new RandomMeasurementStreamGenerator(stations, totalMeasurements, new Random(123));

        using var ms = new MemoryStream();
        byte[] chunk = new byte[512];
        int chunkCount = 0;

        while (generator.HasMore)
        {
            int written = generator.WriteNextChunk(chunk);
            Assert.IsGreaterThan(0, written);
            ms.Write(chunk, 0, written);
            chunkCount++;
        }

        Assert.IsGreaterThan(1, chunkCount);
        Assert.AreEqual(0L, generator.RemainingMeasurements);

        string payload = Encoding.UTF8.GetString(ms.ToArray());
        Assert.EndsWith("\n", payload);

        string[] lines = payload.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual((int)totalMeasurements, lines.Length);

        var distinctStations = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            AssertValidCompactRecord(line, out string stationName);
            distinctStations.Add(stationName);
        }

        Assert.IsGreaterThan(50, distinctStations.Count);
    }

    [TestMethod(DisplayName = "Produces identical byte streams when initialized with the same PRNG seed.")]
    public void WriteNextChunk_SameSeed_ProducesDeterministicBytes()
    {
        Assert.IsTrue(BakedStationsLoader.TryLoad(out string[] stations, out _));

        byte[] run1 = DrainGenerator(new RandomMeasurementStreamGenerator(stations, 100, new Random(98765)));
        byte[] run2 = DrainGenerator(new RandomMeasurementStreamGenerator(stations, 100, new Random(98765)));

        CollectionAssert.AreEqual(run1, run2);
    }

    private static byte[] DrainGenerator(RandomMeasurementStreamGenerator generator)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[1_024];
        while (generator.HasMore)
        {
            int written = generator.WriteNextChunk(buffer);
            ms.Write(buffer, 0, written);
        }

        return ms.ToArray();
    }

    private static void AssertValidCompactRecord(string line, out string stationName)
    {
        Assert.StartsWith("{\"stationName\":\"", line);
        Assert.EndsWith("}", line);

        byte[] utf8 = Encoding.UTF8.GetBytes(line);
        var reader = new Utf8JsonReader(utf8, isFinalBlock: true, state: default);

        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("stationName"u8));
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.String);
        stationName = reader.GetString()!;
        Assert.IsGreaterThanOrEqualTo(1, Encoding.UTF8.GetByteCount(stationName));
        Assert.IsLessThanOrEqualTo(100, Encoding.UTF8.GetByteCount(stationName));

        int afterStation = (int)reader.BytesConsumed;
        Assert.StartsWith(",\"temperature\":", line.Substring(Encoding.UTF8.GetString(utf8[..afterStation]).Length));

        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("temperature"u8));
        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.Number);
        string numberText = Encoding.UTF8.GetString(reader.ValueSpan);
        Assert.Contains('.', numberText);
        Assert.AreEqual(1, numberText.Length - numberText.IndexOf('.') - 1);

        decimal value = decimal.Parse(numberText, CultureInfo.InvariantCulture);
        Assert.IsGreaterThanOrEqualTo(-99.9m, value);
        Assert.IsLessThanOrEqualTo(99.9m, value);

        Assert.IsTrue(reader.Read() && reader.TokenType == JsonTokenType.EndObject);
        Assert.IsFalse(reader.Read());
    }
}
