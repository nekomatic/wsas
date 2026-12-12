using WSAS.Client.Configuration;


namespace WSAS.Client.Tests.Configuration;

[TestClass]
public sealed class MeasurementCountParserTests
{
    [TestMethod(DisplayName = "Resolves raw integers and case-insensitive k/m suffixes into exact 64-bit counts.")]
    [DataRow("1", 1L)]
    [DataRow("1000000", 1_000_000L)]
    [DataRow("1k", 1_000L)]
    [DataRow("250K", 250_000L)]
    [DataRow("1m", 1_000_000L)]
    [DataRow("1000M", 1_000_000_000L)]
    [DataRow("0k", 0L)]
    [DataRow("-5m", -5_000_000L)]
    public void TryParse_ValidSyntax_ResolvesExpectedLong(string rawValue, long expectedCount)
    {
        bool ok = MeasurementCountParser.TryParse(rawValue, out long actualCount, out string? error);

        Assert.IsTrue(ok, error);
        Assert.IsNull(error);
        Assert.AreEqual(expectedCount, actualCount);
    }

    [TestMethod(DisplayName = "Rejects empty values, decimals, whitespace, unknown suffixes, and Int64 overflow.")]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow(" 10k")]
    [DataRow("10k ")]
    [DataRow("10 k")]
    [DataRow("1.5m")]
    [DataRow("+10k")]
    [DataRow("1b")]
    [DataRow("10g")]
    [DataRow("k")]
    [DataRow("-k")]
    [DataRow("99999999999999m")]
    public void TryParse_InvalidSyntaxOrOverflow_ReturnsFalseWithError(string? rawValue)
    {
        bool ok = MeasurementCountParser.TryParse(rawValue, out _, out string? error);

        Assert.IsFalse(ok);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }
}
