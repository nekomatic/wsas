using System.Buffers;
using System.Text;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Tests.Core.Services.Experiments.Parsing;

[TestClass]
public sealed class StationNameNormalizerTests
{
    private readonly StationNameNormalizer _normalizer = new();

    [TestMethod(DisplayName = "Normalizes ASCII and punctuation station names to Camel Case while keeping apostrophe suffixes lowercase.")]
    [DataRow("hamburg\"", "Hamburg")]
    [DataRow("HAMBURG\"", "Hamburg")]
    [DataRow("new york\"", "New York")]
    [DataRow("st. john's\"", "St. John's")]
    [DataRow("ST. JOHN'S\"", "St. John's")]
    [DataRow("rio de janeiro\"", "Rio De Janeiro")]
    [DataRow("saint-denis\"", "Saint-Denis")]
    [DataRow("site } alpha\"", "Site } Alpha")]
    public void ParseAndNormalize_UnescapedAscii_ProducesCamelCase(string inputWithClosingQuote, string expected)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(inputWithClosingQuote)));
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        ParseStep<int> step = _normalizer.ParseAndNormalize(
            ref reader,
            isFinalBlock: true,
            dest,
            1,
            0,
            PipelineConstants.DefaultMaxLineBytes);

        Assert.IsTrue(step.IsOk);
        Assert.AreEqual(expected, new string(dest.Slice(0, step.Value)));
        Assert.IsTrue(reader.End);
    }

    [TestMethod(DisplayName = "Decodes JSON unicode escapes and escaped quotes in a single pass into Camel Case.")]
    public void ParseAndNormalize_EscapedUnicode_DecodesAndNormalizes()
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>("m\\u00fcnch\\u0065n \\\"west\\\"\""u8.ToArray()));
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        ParseStep<int> step = _normalizer.ParseAndNormalize(
            ref reader,
            isFinalBlock: true,
            dest,
            5,
            0,
            PipelineConstants.DefaultMaxLineBytes);

        Assert.IsTrue(step.IsOk);
        Assert.AreEqual("München \"West\"", new string(dest.Slice(0, step.Value)));
    }

    [TestMethod(DisplayName = "Decodes JSON UTF-16 surrogate pair escapes into valid UTF-16 output.")]
    public void ParseAndNormalize_EscapedSurrogatePair_DecodesCleanly()
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>("city \\uD83C\\uDF0D\""u8.ToArray()));
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        ParseStep<int> step = _normalizer.ParseAndNormalize(
            ref reader,
            isFinalBlock: true,
            dest,
            6,
            0,
            PipelineConstants.DefaultMaxLineBytes);

        Assert.IsTrue(step.IsOk);
        Assert.AreEqual("City \U0001F30D", new string(dest.Slice(0, step.Value)));
    }

    [TestMethod(DisplayName = "Returns NeedMoreData when a chunk ends mid-string, mid-escape, or mid-UTF-8 while not final.")]
    public void ParseAndNormalize_TruncatedWhenNotFinal_ReturnsNeedMoreData()
    {
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        var midString = new SequenceReader<byte>(new ReadOnlySequence<byte>("Ham"u8.ToArray()));
        Assert.IsTrue(_normalizer.ParseAndNormalize(ref midString, false, dest, 1, 0, 1024).IsNeedMoreData);

        var midEscape = new SequenceReader<byte>(new ReadOnlySequence<byte>("M\\u00"u8.ToArray()));
        Assert.IsTrue(_normalizer.ParseAndNormalize(ref midEscape, false, dest, 1, 0, 1024).IsNeedMoreData);

        // First byte of 2-byte UTF-8 'ü' (0xC3 0xBC) split across chunk boundary.
        var midUtf8 = new SequenceReader<byte>(new ReadOnlySequence<byte>([(byte)'M', 0xC3]));
        Assert.IsTrue(_normalizer.ParseAndNormalize(ref midUtf8, false, dest, 1, 0, 1024).IsNeedMoreData);
    }

    [TestMethod(DisplayName = "Rejects empty names, invalid UTF-8, bad escapes, and decoded names over 100 UTF-8 bytes within MaxLineBytes.")]
    public void ParseAndNormalize_InvalidInput_ReturnsInvalidStationName()
    {
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        var emptyReader = new SequenceReader<byte>(new ReadOnlySequence<byte>("\""u8.ToArray()));
        ParseStep<int> emptyStep = _normalizer.ParseAndNormalize(ref emptyReader, true, dest, 9, 0, 1024);
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, emptyStep.Error.Code);

        var invalidUtf8 = new SequenceReader<byte>(new ReadOnlySequence<byte>([0xC3, 0x28, (byte)'"']));
        ParseStep<int> utf8Step = _normalizer.ParseAndNormalize(ref invalidUtf8, true, dest, 10, 0, 1024);
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, utf8Step.Error.Code);

        var badEscape = new SequenceReader<byte>(new ReadOnlySequence<byte>("bad\\xescape\""u8.ToArray()));
        ParseStep<int> escStep = _normalizer.ParseAndNormalize(ref badEscape, true, dest, 11, 0, 1024);
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, escStep.Error.Code);

        // 101 escaped ASCII bytes -> 101 decoded UTF-8 bytes within MaxLineBytes -> fails with InvalidStationName.
        string escaped101 = string.Concat(Enumerable.Repeat("\\u0061", 101)) + "\"";
        var overLimit = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(escaped101)));
        ParseStep<int> overStep = _normalizer.ParseAndNormalize(ref overLimit, true, dest, 12, 0, 1024);
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, overStep.Error.Code);
    }

    [TestMethod(DisplayName = "Returns LineTooLong when an oversized station name also exceeds MaxLineBytes.")]
    public void ParseAndNormalize_OversizedStationAndLine_PrioritizesLineTooLong()
    {
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];
        string longTail = new string('S', 110) + "\",\"temperature\":1.0}\n";
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(longTail)));

        // Simulate 16 head bytes already consumed: total line = 146 > 128.
        ParseStep<int> step = _normalizer.ParseAndNormalize(ref reader, true, dest, 1, recordStartConsumed: -16, maxLineBytes: 128);

        Assert.AreEqual(ParseStepStatus.Error, step.Status);
        Assert.AreEqual(PipelineErrorCode.LineTooLong, step.Error.Code);
    }

    [TestMethod(DisplayName = "Returns InternalInvariantViolation when caller provides an undersized destination char buffer.")]
    public void ParseAndNormalize_UndersizedDestinationBuffer_ReturnsInternalInvariantViolation()
    {
        Span<char> tooSmall = stackalloc char[10];
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>("Hamburg\""u8.ToArray()));

        ParseStep<int> step = _normalizer.ParseAndNormalize(ref reader, true, tooSmall, 1, 0, 1024);

        Assert.AreEqual(ParseStepStatus.Error, step.Status);
        Assert.AreEqual(PipelineErrorCode.InternalInvariantViolation, step.Error.Code);
    }
}
