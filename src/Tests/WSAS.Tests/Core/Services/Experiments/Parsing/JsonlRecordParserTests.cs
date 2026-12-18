using System.Buffers;
using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Tests.Core.Services.Experiments.Parsing;

[TestClass]
public sealed class JsonlRecordParserTests
{
    private readonly JsonlRecordParser _recordParser = new();
    private readonly StationNameNormalizer _normalizer = new();
    private readonly TemperatureParser _temperatureParser = new();

    [TestMethod(DisplayName = "Matches ParseHead, ParseMid, and ParseTail across LF, CRLF, and EOF-without-newline records.")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\r\n")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}")]
    public void StepMethods_ValidTerminations_SucceedAndConsumeFullRecord(string raw)
    {
        var sequence = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(raw));
        var reader = new SequenceReader<byte>(sequence);
        Span<char> dest = stackalloc char[PipelineConstants.MaxStationNameChars];

        Assert.IsTrue(_recordParser.ParseHead(ref reader, isFinalBlock: true, 1).IsOk);

        ParseStep<int> stationStep = _normalizer.ParseAndNormalize(
            ref reader,
            isFinalBlock: true,
            dest,
            1,
            0,
            PipelineConstants.DefaultMaxLineBytes);
        Assert.IsTrue(stationStep.IsOk);
        Assert.AreEqual("Hamburg", new string(dest.Slice(0, stationStep.Value)));

        Assert.IsTrue(_recordParser.ParseMid(ref reader, isFinalBlock: true, 1).IsOk);

        ParseStep<short> tempStep = _temperatureParser.ParseTenths(ref reader, isFinalBlock: true, 1);
        Assert.IsTrue(tempStep.IsOk);
        Assert.AreEqual((short)120, tempStep.Value);

        Assert.IsTrue(_recordParser.ParseTail(ref reader, isFinalBlock: true, 1, 0, PipelineConstants.DefaultMaxLineBytes).IsOk);
        Assert.IsTrue(reader.End);
    }

    [TestMethod(DisplayName = "Returns NeedMoreData when ParseHead, ParseMid, or ParseTail hits chunk end on a valid partial prefix while not final.")]
    public void StepMethods_TruncatedValidPrefixWhenNotFinal_ReturnsNeedMoreData()
    {
        var headReader = new SequenceReader<byte>(new ReadOnlySequence<byte>("{\"station"u8.ToArray()));
        Assert.IsTrue(_recordParser.ParseHead(ref headReader, isFinalBlock: false, 1).IsNeedMoreData);

        var midReader = new SequenceReader<byte>(new ReadOnlySequence<byte>(",\"temp"u8.ToArray()));
        Assert.IsTrue(_recordParser.ParseMid(ref midReader, isFinalBlock: false, 1).IsNeedMoreData);

        var tailAfterBrace = new SequenceReader<byte>(new ReadOnlySequence<byte>("}"u8.ToArray()));
        Assert.IsTrue(_recordParser.ParseTail(ref tailAfterBrace, isFinalBlock: false, 1, 0, 1024).IsNeedMoreData);

        var tailAfterCr = new SequenceReader<byte>(new ReadOnlySequence<byte>("}\r"u8.ToArray()));
        Assert.IsTrue(_recordParser.ParseTail(ref tailAfterCr, isFinalBlock: false, 1, 0, 1024).IsNeedMoreData);
    }

    [TestMethod(DisplayName = "Fails fast with MalformedJson on bad head prefix, extra properties, or trailing data after closing brace.")]
    [DataRow("{\"temperature\":12.0}")]
    [DataRow("{bad json")]
    public void ParseHead_InvalidPrefix_ReturnsMalformedJson(string raw)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(raw)));

        ParseStep<Unit> step = _recordParser.ParseHead(ref reader, isFinalBlock: false, 7);

        Assert.AreEqual(ParseStepStatus.Error, step.Status);
        Assert.AreEqual(PipelineErrorCode.MalformedJson, step.Error.Code);
        Assert.AreEqual(7L, step.Error.LineNumber);
    }

    [TestMethod(DisplayName = "Rejects trailing garbage, extra properties, and lone carriage return in ParseTail.")]
    [DataRow("} extra\n")]
    [DataRow(",\"extra\":1}\n")]
    [DataRow("}\r{")]
    public void ParseTail_InvalidTrailingData_ReturnsMalformedJson(string tail)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(tail)));

        ParseStep<Unit> step = _recordParser.ParseTail(ref reader, isFinalBlock: true, 4, 0, 1024);

        Assert.AreEqual(ParseStepStatus.Error, step.Status);
        Assert.AreEqual(PipelineErrorCode.MalformedJson, step.Error.Code);
        Assert.AreEqual(4L, step.Error.LineNumber);
    }
}
