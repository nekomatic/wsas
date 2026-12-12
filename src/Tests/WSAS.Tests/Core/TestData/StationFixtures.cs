using System.Buffers;
using System.Text;

namespace WSAS.Tests.Core.TestData;

internal sealed record StationFixtureGroup(string ExpectedCamelCase, string[] Variants);

internal static class StationFixtures
{
    // Representative baked-in subset (24 groups x 6 variants = 144 entries) from src/Resources/stations.txt
    // covering PDF examples, punctuation/apostrophes, hyphens, abbreviations, Latin diacritics,
    // Cyrillic, Greek, CJK, and >= 16 stations for parallel concurrency tests.
    public static readonly StationFixtureGroup[] AllGroups =
    [
        // PDF specification examples
        new("Hamburg", ["hamburg", "HAMBURG", "Hamburg", "hAmBuRg", "HaMbUrG", "hAMBURG"]),
        new("New York", ["new york", "NEW YORK", "New York", "nEw YoRk", "NeW yOrK", "nEW york"]),
        new("Rio De Janeiro", ["rio de janeiro", "RIO DE JANEIRO", "Rio De Janeiro", "rIo De JaNeIrO", "RiO dE jAnEiRo", "rIO de janeiro"]),
        new("St. John's", ["st. john's", "ST. JOHN'S", "St. John's", "sT. jOhN's", "St. JoHn'S", "sT. john's"]),

        // Single-word and multi-word ASCII
        new("Berlin", ["berlin", "BERLIN", "Berlin", "bErLiN", "BeRlIn", "bERLIN"]),
        new("Oslo", ["oslo", "OSLO", "Oslo", "oSlO", "OsLo", "oSLO"]),
        new("Salt Lake City", ["salt lake city", "SALT LAKE CITY", "Salt Lake City", "sAlT lAkE cItY", "SaLt LaKe CiTy", "sALT lake city"]),

        // Apostrophes and mixed punctuation
        new("O'hare", ["o'hare", "O'HARE", "O'hare", "o'HaRe", "O'hArE", "o'HARE"]),
        new("Côte D'ivoire", ["côte d'ivoire", "CÔTE D'IVOIRE", "Côte D'ivoire", "cÔtE d'IvOiRe", "CôTe D'iVoIrE", "cÔTE d'ivoire"]),
        new("Val-D'isère", ["val-d'isère", "VAL-D'ISÈRE", "Val-D'isère", "vAl-D'iSèRe", "VaL-d'IsÈrE", "vAL-d'isère"]),
        new("Saint-John's-By-The-Sea", ["saint-john's-by-the-sea", "SAINT-JOHN'S-BY-THE-SEA", "Saint-John's-By-The-Sea", "sAiNt-JoHn'S-bY-tHe-SeA", "SaInT-jOhN's-By-ThE-sEa", "sAINT-john's-by-the-sea"]),

        // Abbreviations and hyphenated names
        new("St. Louis", ["st. louis", "ST. LOUIS", "St. Louis", "sT. lOuIs", "St. LoUiS", "sT. louis"]),
        new("Port-Au-Prince", ["port-au-prince", "PORT-AU-PRINCE", "Port-Au-Prince", "pOrT-aU-pRiNcE", "PoRt-Au-PrInCe", "pORT-au-prince"]),
        new("Baden-Baden", ["baden-baden", "BADEN-BADEN", "Baden-Baden", "bAdEn-BaDeN", "BaDeN-bAdEn", "bADEN-baden"]),

        // Latin diacritics
        new("Zürich", ["zürich", "ZÜRICH", "Zürich", "zÜrIcH", "ZüRiCh", "zÜRICH"]),
        new("Reykjavík", ["reykjavík", "REYKJAVÍK", "Reykjavík", "rEyKjAvÍk", "ReYkJaVíK", "rEYKJAVÍK"]),
        new("Łódź", ["łódź", "ŁÓDŹ", "Łódź", "łÓdŹ", "ŁóDź", "łÓDŹ"]),
        new("Brașov", ["brașov", "BRAȘOV", "Brașov", "bRaȘoV", "BrAșOv", "bRAȘOV"]),

        // Non-Latin LTR scripts (Cyrillic, Greek, CJK)
        new("Київ", ["київ", "КИЇВ", "Київ", "кИїВ", "КиЇв", "кИЇВ"]),
        new("Αθήνα", ["αθήνα", "ΑΘΉΝΑ", "Αθήνα", "αΘήΝα", "ΑθΉνΑ", "αΘΉΝΑ"]),
        new("東京 Station", ["東京 station", "東京 STATION", "東京 Station", "東京 sTaTiOn", "東京 StAtIoN", "東京 sTATION"]),
        new("さっぽろ Park", ["さっぽろ park", "さっぽろ PARK", "さっぽろ Park", "さっぽろ pArK", "さっぽろ PaRk", "さっぽろ pARK"]),
        new("广州 South", ["广州 south", "广州 SOUTH", "广州 South", "广州 sOuTh", "广州 SoUtH", "广州 sOUTH"]),
        new("臺北 Harbor", ["臺北 harbor", "臺北 HARBOR", "臺北 Harbor", "臺北 hArBoR", "臺北 HaRbOr", "臺北 hARBOR"]),
    ];

    public static ReadOnlySequence<byte> CreateChunkedSequence(string text, int segmentSize)
        => CreateChunkedSequence(Encoding.UTF8.GetBytes(text), segmentSize);

    public static ReadOnlySequence<byte> CreateChunkedSequence(byte[] data, int segmentSize)
    {
        if (data.Length == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        if (segmentSize >= data.Length)
        {
            return new ReadOnlySequence<byte>(data);
        }

        var segments = new List<byte[]>();
        for (int offset = 0; offset < data.Length; offset += segmentSize)
        {
            int len = System.Math.Min(segmentSize, data.Length - offset);
            segments.Add(data.AsSpan(offset, len).ToArray());
        }

        return CreateMultiSegmentSequence(segments);
    }

    public static ReadOnlySequence<byte> CreateMultiSegmentSequence(params IReadOnlyList<byte[]> segments)
    {
        if (segments.Count == 0)
        {
            return ReadOnlySequence<byte>.Empty;
        }

        if (segments.Count == 1)
        {
            return new ReadOnlySequence<byte>(segments[0]);
        }

        TestSegment first = new(segments[0]);
        TestSegment current = first;
        for (int i = 1; i < segments.Count; i++)
        {
            current = current.Append(segments[i]);
        }

        return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
    }

    private sealed class TestSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public TestSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new TestSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length
            };
            Next = next;
            return next;
        }
    }
}
