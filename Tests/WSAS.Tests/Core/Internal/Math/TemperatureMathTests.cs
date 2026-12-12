using System.Globalization;
using System.Text;
using WSAS.Core.Internal.Math;

namespace WSAS.Tests.Core.Internal.Math;

[TestClass]
public sealed class TemperatureMathTests
{
    [TestMethod(DisplayName = "Parses valid one-decimal UTF-8 temperatures across all sign and digit-count forms.")]
    [DataRow("-99.9", (short)-999)]
    [DataRow("-15.0", (short)-150)]
    [DataRow("-10.0", (short)-100)]
    [DataRow("-9.9", (short)-99)]
    [DataRow("-2.3", (short)-23)]
    [DataRow("-0.1", (short)-1)]
    [DataRow("0.0", (short)0)]
    [DataRow("0.1", (short)1)]
    [DataRow("5.0", (short)50)]
    [DataRow("9.1", (short)91)]
    [DataRow("9.9", (short)99)]
    [DataRow("10.0", (short)100)]
    [DataRow("12.0", (short)120)]
    [DataRow("92.0", (short)920)]
    [DataRow("99.0", (short)990)]
    [DataRow("99.9", (short)999)]
    public void TryParseTenths_ValidTemperatures_ReturnsExactTenths(string input, short expectedTenths)
    {
        bool parsed = TemperatureMath.TryParseTenths(Encoding.UTF8.GetBytes(input), out short actual);

        Assert.IsTrue(parsed);
        Assert.AreEqual(expectedTenths, actual);
    }

    [TestMethod(DisplayName = "Normalizes negative zero '-0.0' to zero tenths when parsing.")]
    public void TryParseTenths_NegativeZero_NormalizesToZero()
    {
        bool parsed = TemperatureMath.TryParseTenths("-0.0"u8, out short actual);

        Assert.IsTrue(parsed);
        Assert.AreEqual((short)0, actual);
    }

    [TestMethod(DisplayName = "Emits invariant ASCII UTF-8 bytes with mandatory single decimal digit when formatting tenths.")]
    [DataRow((short)-999, "-99.9")]
    [DataRow((short)-150, "-15.0")]
    [DataRow((short)-23, "-2.3")]
    [DataRow((short)-1, "-0.1")]
    [DataRow((short)0, "0.0")]
    [DataRow((short)1, "0.1")]
    [DataRow((short)91, "9.1")]
    [DataRow((short)920, "92.0")]
    [DataRow((short)999, "99.9")]
    public void TryFormatTenths_ValidTenths_WritesExpectedUtf8Bytes(short tenths, string expectedText)
    {
        Span<byte> buffer = stackalloc byte[TemperatureMath.MaxFormattedByteLength];

        bool ok = TemperatureMath.TryFormatTenths(tenths, buffer, out int bytesWritten);

        Assert.IsTrue(ok);
        Assert.AreEqual(Encoding.UTF8.GetByteCount(expectedText), bytesWritten);
        Assert.AreEqual(expectedText, Encoding.UTF8.GetString(buffer[..bytesWritten]));
    }

    [TestMethod(DisplayName = "Converts tenths with scale 1 preserved in both numeric value and InvariantCulture text.")]
    [DataRow((short)0, "0.0")]
    [DataRow((short)120, "12.0")]
    [DataRow((short)-1, "-0.1")]
    [DataRow((short)-999, "-99.9")]
    [DataRow((short)999, "99.9")]
    public void TenthsToDecimal_PreservesScaleOne(short tenths, string expectedInvariant)
    {
        decimal actual = TemperatureMath.TenthsToDecimal(tenths);

        Assert.AreEqual(expectedInvariant, actual.ToString(CultureInfo.InvariantCulture));
        Assert.AreEqual(decimal.Parse(expectedInvariant, CultureInfo.InvariantCulture), actual);
    }

    [TestMethod(DisplayName = "Enforces [-999, 999] boundaries without signed or unsigned wrap-around at short extremes.")]
    [DataRow((short)-1000, false)]
    [DataRow((short)-999, true)]
    [DataRow((short)0, true)]
    [DataRow((short)999, true)]
    [DataRow((short)1000, false)]
    [DataRow(short.MinValue, false)]
    [DataRow(short.MaxValue, false)]
    public void IsValidTenths_EnforcesExactBoundaries(short tenths, bool expectedValid)
    {
        Assert.AreEqual(expectedValid, TemperatureMath.IsValidTenths(tenths));
    }

    [TestMethod(DisplayName = "Rejects out-of-range magnitudes, missing or extra fractional digits, and invalid JSON number syntax.")]
    [DataRow("-100.0")]
    [DataRow("100.0")]
    [DataRow("999.0")]
    [DataRow("0")]
    [DataRow("-0")]
    [DataRow("5")]
    [DataRow("12")]
    [DataRow("-10")]
    [DataRow("99")]
    [DataRow("-99")]
    [DataRow("12.34")]
    [DataRow("0.00")]
    [DataRow("-0.00")]
    [DataRow("99.99")]
    [DataRow(".1")]
    [DataRow("-.1")]
    [DataRow(".5")]
    [DataRow("-.5")]
    [DataRow("12.")]
    [DataRow("-1.")]
    [DataRow("1..0")]
    [DataRow("1.2.3")]
    [DataRow("+0.0")]
    [DataRow("+12.0")]
    [DataRow("--1.0")]
    [DataRow("00")]
    [DataRow("00.0")]
    [DataRow("01")]
    [DataRow("01.5")]
    [DataRow("-01.5")]
    [DataRow("09.1")]
    [DataRow("-09.1")]
    [DataRow("1e1")]
    [DataRow("1.0E0")]
    [DataRow("")]
    [DataRow("-")]
    [DataRow(" 12.0")]
    [DataRow("12.0 ")]
    [DataRow("NaN")]
    [DataRow("Infinity")]
    [DataRow("12,3")]
    public void TryParseTenths_InvalidFormats_ReturnsFalse(string input)
    {
        bool parsed = TemperatureMath.TryParseTenths(Encoding.UTF8.GetBytes(input), out short actual);

        Assert.IsFalse(parsed);
        Assert.AreEqual((short)0, actual);
    }

    [TestMethod(DisplayName = "Returns false when tenths are out of range or destination buffer has fewer than 5 bytes.")]
    public void TryFormatTenths_OutOfRangeOrSmallBuffer_ReturnsFalse()
    {
        Span<byte> validBuffer = stackalloc byte[5];
        Assert.IsFalse(TemperatureMath.TryFormatTenths(-1000, validBuffer, out int w1));
        Assert.AreEqual(0, w1);
        Assert.IsFalse(TemperatureMath.TryFormatTenths(1000, validBuffer, out int w2));
        Assert.AreEqual(0, w2);
        Assert.IsFalse(TemperatureMath.TryFormatTenths(short.MinValue, validBuffer, out int w3));
        Assert.AreEqual(0, w3);
        Assert.IsFalse(TemperatureMath.TryFormatTenths(short.MaxValue, validBuffer, out int w4));
        Assert.AreEqual(0, w4);

        Span<byte> undersizedBuffer = stackalloc byte[4];
        Assert.IsFalse(TemperatureMath.TryFormatTenths(0, undersizedBuffer, out int w5));
        Assert.AreEqual(0, w5);
    }

    [TestMethod(DisplayName = "Uses invariant dot decimal formatting and parsing when thread culture uses comma decimals.")]
    public void ParseAndFormat_UnderCommaDecimalCulture_UsesInvariantDot()
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");

            Assert.IsTrue(TemperatureMath.TryParseTenths("-12.3"u8, out short tenths));
            Assert.AreEqual((short)-123, tenths);
            Assert.IsFalse(TemperatureMath.TryParseTenths("-12,3"u8, out _));

            Span<byte> buffer = stackalloc byte[TemperatureMath.MaxFormattedByteLength];
            Assert.IsTrue(TemperatureMath.TryFormatTenths(tenths, buffer, out int written));
            Assert.AreEqual("-12.3", Encoding.UTF8.GetString(buffer[..written]));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}
