using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Normalization;
using WSAS.Tests.Core.TestData;

namespace WSAS.Tests.Core.Internal.Normalization;

[TestClass]
public sealed class StationNameAlgorithmsTests
{
    [TestMethod(DisplayName = "TryToCamelCase normalizes specification examples and all 106 station groups (636 variants) accurately.")]
    public void TryToCamelCase_AllStationFixtureVariants_MatchExpectedCamelCase()
    {
        foreach (StationFixtureGroup group in StationFixtures.AllGroups)
        {
            foreach (string variant in group.Variants)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(variant);
                Result<AggregationError, string> result = StationNameAlgorithms.TryToCamelCase(utf8, 42);

                Assert.IsTrue(result.TryGetValue(out string? actual), $"Variant '{variant}' failed.");
                Assert.AreEqual(group.ExpectedCamelCase, actual, $"Variant '{variant}' produced unexpected Camel Case.");
            }
        }
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 and ComputeHash produce identical folded keys and hashes across all 6 variants of each station.")]
    public void TryFoldToUtf8AndComputeHash_AllStationVariants_FoldIdentically()
    {
        const ulong seed = 0x1234_5678_9ABC_DEF0UL;
        Span<byte> foldedBuffer = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];

        foreach (StationFixtureGroup group in StationFixtures.AllGroups)
        {
            string? baselineFolded = null;
            ulong baselineHash = 0;

            foreach (string variant in group.Variants)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(variant);
                Result<AggregationError, int> foldResult = StationNameAlgorithms.TryFoldToUtf8(utf8, foldedBuffer, 1);
                Assert.IsTrue(foldResult.TryGetValue(out int foldedLen), $"Folding '{variant}' failed.");

                ReadOnlySpan<byte> foldedSpan = foldedBuffer[..foldedLen];
                string foldedText = Encoding.UTF8.GetString(foldedSpan);
                ulong hash = StationNameAlgorithms.ComputeHash(foldedSpan, seed);

                if (baselineFolded is null)
                {
                    baselineFolded = foldedText;
                    baselineHash = hash;
                }
                else
                {
                    Assert.AreEqual(baselineFolded, foldedText);
                    Assert.AreEqual(baselineHash, hash);
                }
            }
        }
    }

    [TestMethod(DisplayName = "ComputeHash is deterministic for identical seeds and varies across distinct seeds.")]
    public void ComputeHash_DeterministicPerSeedAndDiffersAcrossSeeds()
    {
        byte[] key = Encoding.UTF8.GetBytes("st. john's");

        ulong h1 = StationNameAlgorithms.ComputeHash(key, 11UL);
        ulong h2 = StationNameAlgorithms.ComputeHash(key, 11UL);
        ulong h3 = StationNameAlgorithms.ComputeHash(key, 22UL);

        Assert.AreEqual(h1, h2);
        Assert.AreNotEqual(h1, h3);
    }

    [TestMethod(DisplayName = "TryToCamelCase preserves apostrophes inside words while capitalizing letters after leading apostrophe or hyphens.")]
    [DataRow("st. john's", "St. John's")]
    [DataRow("ST. JOHN'S", "St. John's")]
    [DataRow("o'hare", "O'hare")]
    [DataRow("'s-hertogenbosch", "'S-Hertogenbosch")]
    [DataRow("val-d\u2019is\u00E8re", "Val-D\u2019is\u00E8re")]
    [DataRow("station-1a", "Station-1a")]
    [DataRow("port-au-prince", "Port-Au-Prince")]
    public void TryToCamelCase_PunctuationAndApostrophes_FormatCorrectly(string input, string expected)
    {
        Result<AggregationError, string> result = StationNameAlgorithms.TryToCamelCase(Encoding.UTF8.GetBytes(input));

        Assert.IsTrue(result.TryGetValue(out string? actual));
        Assert.AreEqual(expected, actual);
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 and TryToCamelCase normalize individual whitespace characters 1-to-1 to ASCII space without collapsing or trimming.")]
    [DataRow("new   york", "New   York", "new   york")]
    [DataRow("\thamburg ", " Hamburg ", " hamburg ")]
    [DataRow("new\t \u00A0york", "New   York", "new   york")]
    [DataRow(" ", " ", " ")]
    [DataRow("   ", "   ", "   ")]
    [DataRow("\t", " ", " ")]
    public void WhitespaceNormalization_PreservesIndividualLengthAndNormalizesToSpace(
        string input,
        string expectedCamelCase,
        string expectedFolded)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        Span<byte> foldedBuffer = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];

        Result<AggregationError, string> camelResult = StationNameAlgorithms.TryToCamelCase(utf8, 3);
        Result<AggregationError, int> foldResult = StationNameAlgorithms.TryFoldToUtf8(utf8, foldedBuffer, 3);

        Assert.IsTrue(camelResult.TryGetValue(out string? actualCamel));
        Assert.AreEqual(expectedCamelCase, actualCamel);

        Assert.IsTrue(foldResult.TryGetValue(out int foldedLen));
        Assert.AreEqual(expectedFolded, Encoding.UTF8.GetString(foldedBuffer[..foldedLen]));
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 treats distinct whitespace-only lengths as distinct keys.")]
    public void WhitespaceOnlyKeys_DistinctLengthsProduceDistinctFoldedBytes()
    {
        Span<byte> buf1 = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];
        Span<byte> buf2 = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];

        Assert.IsTrue(StationNameAlgorithms.TryFoldToUtf8(" "u8, buf1).TryGetValue(out int len1));
        Assert.IsTrue(StationNameAlgorithms.TryFoldToUtf8("  "u8, buf2).TryGetValue(out int len2));

        Assert.AreEqual(1, len1);
        Assert.AreEqual(2, len2);
        Assert.IsFalse(buf1[..len1].SequenceEqual(buf2[..len2]));
    }

    [TestMethod(DisplayName = "ValidateByteLength, TryFoldToUtf8, and TryToCamelCase enforce exact 1..100 UTF-8 byte boundaries.")]
    public void ByteLengthBoundaries_EnforceOneToHundredUtf8Bytes()
    {
        Span<byte> foldBuf = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];

        byte[] empty = [];
        byte[] oneByte = "a"u8.ToArray();
        byte[] hundredAscii = Encoding.UTF8.GetBytes(new string('x', 100));
        byte[] hundredUtf8 = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("ü", 50))); // 50 chars * 2 bytes = 100 bytes
        byte[] hundredOneAscii = Encoding.UTF8.GetBytes(new string('x', 101));
        byte[] hundredOneUtf8 = Encoding.UTF8.GetBytes("a" + string.Concat(Enumerable.Repeat("ü", 50)));

        Assert.AreEqual(100, hundredAscii.Length);
        Assert.AreEqual(100, hundredUtf8.Length);
        Assert.AreEqual(101, hundredOneAscii.Length);
        Assert.AreEqual(101, hundredOneUtf8.Length);

        foreach (byte[] invalid in new[] { empty, hundredOneAscii, hundredOneUtf8 })
        {
            Assert.IsTrue(StationNameAlgorithms.ValidateByteLength(invalid, 19).TryGetError(out AggregationError lenErr));
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, lenErr.Code);
            Assert.AreEqual(19L, lenErr.LineNumber);

            Assert.IsTrue(StationNameAlgorithms.TryFoldToUtf8(invalid, foldBuf, 19).TryGetError(out AggregationError foldErr));
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, foldErr.Code);

            Assert.IsTrue(StationNameAlgorithms.TryToCamelCase(invalid, 19).TryGetError(out AggregationError camelErr));
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, camelErr.Code);
        }

        foreach (byte[] valid in new[] { oneByte, hundredAscii, hundredUtf8 })
        {
            Assert.IsTrue(StationNameAlgorithms.ValidateByteLength(valid).TryGetValue(out _));
            Assert.IsTrue(StationNameAlgorithms.TryFoldToUtf8(valid, foldBuf).TryGetValue(out _));
            Assert.IsTrue(StationNameAlgorithms.TryToCamelCase(valid).TryGetValue(out _));
        }
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 and TryToCamelCase reject malformed UTF-8 byte sequences with InvalidStationName.")]
    public void MalformedUtf8Sequences_ReturnInvalidStationName()
    {
        Span<byte> foldBuf = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];
        byte[][] invalidSequences =
        [
            [0xC3],              // Truncated 2-byte UTF-8 sequence
            [0xE2, 0x28, 0xA1],  // Invalid continuation byte
            [0xC0, 0xAF]         // Overlong encoding
        ];

        foreach (byte[] bad in invalidSequences)
        {
            Assert.IsTrue(StationNameAlgorithms.TryFoldToUtf8(bad, foldBuf, 7).TryGetError(out AggregationError foldErr));
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, foldErr.Code);
            Assert.AreEqual(7L, foldErr.LineNumber);

            Assert.IsTrue(StationNameAlgorithms.TryToCamelCase(bad, 7).TryGetError(out AggregationError camelErr));
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, camelErr.Code);
            Assert.AreEqual(7L, camelErr.LineNumber);
        }
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 and TryToCamelCase handle 4-byte supplementary UTF-8 letters across surrogate pairs cleanly.")]
    public void SupplementaryUtf8Runes_FoldAndCamelCaseCleanly()
    {
        // U+10437 DESERET SMALL LETTER YEE -> uppercase U+1040F DESERET CAPITAL LETTER YEE (4 UTF-8 bytes, 2 UTF-16 chars).
        byte[] input = Encoding.UTF8.GetBytes("\U00010437\U00010437 \U0001040F");
        Span<byte> foldBuf = stackalloc byte[StationNameAlgorithms.MaxFoldedByteBufferSize];

        Result<AggregationError, string> camelResult = StationNameAlgorithms.TryToCamelCase(input);
        Result<AggregationError, int> foldResult = StationNameAlgorithms.TryFoldToUtf8(input, foldBuf);

        Assert.IsTrue(camelResult.TryGetValue(out string? camel));
        Assert.AreEqual("\U0001040F\U00010437 \U0001040F", camel);

        Assert.IsTrue(foldResult.TryGetValue(out int foldedLen));
        Assert.AreEqual("\U00010437\U00010437 \U00010437", Encoding.UTF8.GetString(foldBuf[..foldedLen]));
    }

    [TestMethod(DisplayName = "TryFoldToUtf8 returns UnexpectedFailure when destination buffer has fewer than 256 bytes.")]
    public void TryFoldToUtf8_UndersizedBuffer_ReturnsUnexpectedFailure()
    {
        Span<byte> small = stackalloc byte[255];

        Result<AggregationError, int> result = StationNameAlgorithms.TryFoldToUtf8("Hamburg"u8, small, 9);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, err.Code);
        Assert.AreEqual(9L, err.LineNumber);
    }
}
