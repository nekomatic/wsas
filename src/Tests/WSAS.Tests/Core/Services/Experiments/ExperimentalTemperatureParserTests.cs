using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments;

namespace WSAS.Tests.Core.Services.Experiments;

[TestClass]
public sealed class ExperimentalTemperatureParserTests
{
    [TestMethod(DisplayName = "Parses valid temperatures across full [-99.9, 99.9] range into exact signed tenths.")]
    [DataRow("-99.9", (short)-999)]
    [DataRow("-12.3", (short)-123)]
    [DataRow("-0.5", (short)-5)]
    [DataRow("-0.0", (short)0)]
    [DataRow("0.0", (short)0)]
    [DataRow("0.5", (short)5)]
    [DataRow("12.0", (short)120)]
    [DataRow("99.9", (short)999)]
    public void ParseTenths_ValidTemperatures_ReturnsExactTenths(string raw, short expectedTenths)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(raw);

        Result<PipelineError, short> result = ExperimentalTemperatureParser.ParseTenths(bytes, 1);

        Assert.IsTrue(result.TryGetValue(out short actual));
        Assert.AreEqual(expectedTenths, actual);
    }

    [TestMethod(DisplayName = "Rejects out-of-range, missing-decimal, multi-decimal, leading-zero, and malformed temperature values.")]
    [DataRow("")]
    [DataRow("12")]
    [DataRow("12.34")]
    [DataRow("100.0")]
    [DataRow("-100.0")]
    [DataRow("01.2")]
    [DataRow("-00.5")]
    [DataRow("+12.0")]
    [DataRow("12,0")]
    [DataRow("1e2")]
    [DataRow(".5")]
    public void ParseTenths_InvalidTemperatures_ReturnsInvalidTemperature(string raw)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(raw);

        Result<PipelineError, short> result = ExperimentalTemperatureParser.ParseTenths(bytes, 9);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.InvalidTemperature, error.Code);
        Assert.AreEqual(9L, error.LineNumber);
    }
}
