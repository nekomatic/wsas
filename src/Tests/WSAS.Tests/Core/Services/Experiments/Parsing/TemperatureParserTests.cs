using System.Buffers;
using System.Text;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Tests.Core.Services.Experiments.Parsing;

[TestClass]
public sealed class TemperatureParserTests
{
    private readonly TemperatureParser _parser = new();

    [TestMethod(DisplayName = "Parses valid temperatures across full [-99.9, 99.9] range into exact signed tenths.")]
    [DataRow("-99.9}", (short)-999)]
    [DataRow("-12.3}", (short)-123)]
    [DataRow("-0.5}", (short)-5)]
    [DataRow("-0.0}", (short)0)]
    [DataRow("0.0}", (short)0)]
    [DataRow("0.5}", (short)5)]
    [DataRow("12.0}", (short)120)]
    [DataRow("99.9}", (short)999)]
    public void ParseTenths_ValidTemperatures_ReturnsExactTenths(string raw, short expectedTenths)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(raw)));

        ParseStep<short> step = _parser.ParseTenths(ref reader, isFinalBlock: true, 1);

        Assert.IsTrue(step.IsOk);
        Assert.AreEqual(expectedTenths, step.Value);
    }

    [TestMethod(DisplayName = "Returns NeedMoreData when temperature bytes are truncated mid-number while not final.")]
    [DataRow("")]
    [DataRow("-")]
    [DataRow("12")]
    [DataRow("12.")]
    [DataRow("12.3")]
    public void ParseTenths_TruncatedWhenNotFinal_ReturnsNeedMoreData(string raw)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(raw)));

        ParseStep<short> step = _parser.ParseTenths(ref reader, isFinalBlock: false, 1);

        Assert.IsTrue(step.IsNeedMoreData);
    }

    [TestMethod(DisplayName = "Rejects out-of-range, missing-decimal, multi-decimal, leading-zero, quoted, and malformed temperature values.")]
    [DataRow("")]
    [DataRow("12}")]
    [DataRow("12.34}")]
    [DataRow("100.0}")]
    [DataRow("-100.0}")]
    [DataRow("01.2}")]
    [DataRow("-00.5}")]
    [DataRow("+12.0}")]
    [DataRow("12,0}")]
    [DataRow("1e2}")]
    [DataRow(".5}")]
    [DataRow("\"12.0\"}")]
    public void ParseTenths_InvalidTemperatures_ReturnsInvalidTemperature(string raw)
    {
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes(raw)));

        ParseStep<short> step = _parser.ParseTenths(ref reader, isFinalBlock: true, 9);

        Assert.AreEqual(ParseStepStatus.Error, step.Status);
        Assert.AreEqual(PipelineErrorCode.InvalidTemperature, step.Error.Code);
        Assert.AreEqual(9L, step.Error.LineNumber);
    }
}
