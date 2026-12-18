using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments;

namespace WSAS.Tests.Core.Services.Experiments;

[TestClass]
public sealed class ExperimentalStationNameNormalizerTests
{
    [TestMethod(DisplayName = "Normalizes ASCII and punctuation station names to Camel Case while keeping apostrophe suffixes lowercase.")]
    [DataRow("hamburg", "Hamburg")]
    [DataRow("HAMBURG", "Hamburg")]
    [DataRow("new york", "New York")]
    [DataRow("st. john's", "St. John's")]
    [DataRow("ST. JOHN'S", "St. John's")]
    [DataRow("rio de janeiro", "Rio De Janeiro")]
    [DataRow("saint-denis", "Saint-Denis")]
    public void DecodeAndNormalize_UnescapedAscii_ProducesCamelCase(string input, string expected)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(input);
        Span<char> dest = stackalloc char[100];

        Result<PipelineError, int> result = ExperimentalStationNameNormalizer.DecodeAndNormalize(utf8, isEscaped: false, dest, 1);

        Assert.IsTrue(result.TryGetValue(out int length));
        Assert.AreEqual(expected, new string(dest.Slice(0, length)));
    }

    [TestMethod(DisplayName = "Decodes JSON unicode escapes and normalizes multi-byte UTF-8 names to Camel Case.")]
    public void DecodeAndNormalize_EscapedUnicode_DecodesAndNormalizes()
    {
        byte[] rawEscaped = "m\\u00fcnch\\u0065n \\\"west\\\""u8.ToArray();
        Span<char> dest = stackalloc char[100];

        Result<PipelineError, int> result = ExperimentalStationNameNormalizer.DecodeAndNormalize(rawEscaped, isEscaped: true, dest, 5);

        Assert.IsTrue(result.TryGetValue(out int length));
        Assert.AreEqual("München \"West\"", new string(dest.Slice(0, length)));
    }

    [TestMethod(DisplayName = "Decodes JSON UTF-16 surrogate pair escapes into valid UTF-16 output.")]
    public void DecodeAndNormalize_EscapedSurrogatePair_DecodesCleanly()
    {
        // U+1F30D (Earth Globe Europe-Africa) = \uD83C\uDF0D
        byte[] rawEscaped = "city \\uD83C\\uDF0D"u8.ToArray();
        Span<char> dest = stackalloc char[100];

        Result<PipelineError, int> result = ExperimentalStationNameNormalizer.DecodeAndNormalize(rawEscaped, isEscaped: true, dest, 6);

        Assert.IsTrue(result.TryGetValue(out int length));
        Assert.AreEqual("City \U0001F30D", new string(dest.Slice(0, length)));
    }

    [TestMethod(DisplayName = "Rejects invalid UTF-8 bytes, invalid escapes, and decoded names over 100 UTF-8 bytes.")]
    public void DecodeAndNormalize_InvalidInput_ReturnsInvalidStationName()
    {
        Span<char> dest = stackalloc char[100];

        byte[] invalidUtf8 = [0xC3, 0x28];
        Result<PipelineError, int> invalidUtf8Result = ExperimentalStationNameNormalizer.DecodeAndNormalize(invalidUtf8, isEscaped: false, dest, 10);
        Assert.IsTrue(invalidUtf8Result.TryGetError(out PipelineError utf8Err));
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, utf8Err.Code);

        byte[] badEscape = "bad\\xescape"u8.ToArray();
        Result<PipelineError, int> badEscapeResult = ExperimentalStationNameNormalizer.DecodeAndNormalize(badEscape, isEscaped: true, dest, 11);
        Assert.IsTrue(badEscapeResult.TryGetError(out PipelineError escErr));
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, escErr.Code);

        // 101 escaped ASCII bytes -> 101 decoded UTF-8 bytes -> must fail fast.
        string escaped101 = string.Concat(Enumerable.Repeat("\\u0061", 101));
        byte[] rawOverLimit = Encoding.UTF8.GetBytes(escaped101);
        Result<PipelineError, int> overLimitResult = ExperimentalStationNameNormalizer.DecodeAndNormalize(rawOverLimit, isEscaped: true, dest, 12);
        Assert.IsTrue(overLimitResult.TryGetError(out PipelineError overErr));
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, overErr.Code);
    }
}
