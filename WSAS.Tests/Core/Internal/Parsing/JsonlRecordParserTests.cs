using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Parsing;
using WSAS.Tests.Core.TestData;

namespace WSAS.Tests.Core.Internal.Parsing;

[TestClass]
public sealed class JsonlRecordParserTests
{
    private readonly JsonlRecordParser _parser = new();

    [TestMethod(DisplayName = "TryParseLine parses compact unescaped JSONL records across representative scripts and temperatures.")]
    [DataRow("hamburg", "12.0", (short)120)]
    [DataRow("ST. JOHN'S", "-99.9", (short)-999)]
    [DataRow("Łódź", "-0.0", (short)0)]
    [DataRow("Brașov", "0.0", (short)0)]
    [DataRow("Київ", "-2.3", (short)-23)]
    [DataRow("Αθήνα", "9.1", (short)91)]
    [DataRow("東京 Station", "92.0", (short)920)]
    [DataRow("臺北 Harbor", "99.9", (short)999)]
    public void TryParseLine_ValidCompactRecords_ExtractsUtf8AndTenths(
        string stationName,
        string temperatureText,
        short expectedTenths)
    {
        byte[] line = Encoding.UTF8.GetBytes($"{{\"stationName\":\"{stationName}\",\"temperature\":{temperatureText}}}");
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        Result<AggregationError, Unit> result = _parser.TryParseLine(
            line,
            scratch,
            lineNumber: 1,
            out ReadOnlySpan<byte> parsedStation,
            out short parsedTenths);

        Assert.IsTrue(result.TryGetValue(out _));
        Assert.AreEqual(stationName, Encoding.UTF8.GetString(parsedStation));
        Assert.AreEqual(expectedTenths, parsedTenths);
    }

    [TestMethod(DisplayName = "TryParseLine parses all 636 station fixture variants into exact UTF-8 spans.")]
    public void TryParseLine_AllStationFixtureVariants_ParseCleanly()
    {
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        foreach (StationFixtureGroup group in StationFixtures.AllGroups)
        {
            foreach (string variant in group.Variants)
            {
                byte[] line = Encoding.UTF8.GetBytes($"{{\"stationName\":\"{variant}\",\"temperature\":15.5}}");
                Result<AggregationError, Unit> result = _parser.TryParseLine(
                    line,
                    scratch,
                    lineNumber: 3,
                    out ReadOnlySpan<byte> parsedStation,
                    out short parsedTenths);

                Assert.IsTrue(result.TryGetValue(out _));
                Assert.AreEqual(variant, Encoding.UTF8.GetString(parsedStation));
                Assert.AreEqual((short)155, parsedTenths);
            }
        }
    }

    [TestMethod(DisplayName = "TryParseLine decodes JSON-escaped station names and preserves escaped internal whitespace.")]
    [DataRow("{\"stationName\":\"A\\\"B\\\\C\",\"temperature\":1.0}", "A\"B\\C", (short)10)]
    [DataRow("{\"stationName\":\"New\\t \\u00A0York\",\"temperature\":-15.0}", "New\t \u00A0York", (short)-150)]
    [DataRow("{\"stationName\":\"Z\\u00FCrich\",\"temperature\":0.0}", "Zürich", (short)0)]
    [DataRow("{\"stationName\":\"\\u6771\\u4EAC\",\"temperature\":9.1}", "東京", (short)91)]
    [DataRow("{\"stationName\":\"   \",\"temperature\":1.5}", "   ", (short)15)]
    [DataRow("{\"stationName\":\"\\t\",\"temperature\":2.5}", "\t", (short)25)]
    public void TryParseLine_EscapedAndWhitespaceStationNames_DecodeCleanly(
        string jsonLine,
        string expectedStation,
        short expectedTenths)
    {
        byte[] line = Encoding.UTF8.GetBytes(jsonLine);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        Result<AggregationError, Unit> result = _parser.TryParseLine(
            line,
            scratch,
            lineNumber: 5,
            out ReadOnlySpan<byte> parsedStation,
            out short parsedTenths);

        Assert.IsTrue(result.TryGetValue(out _));
        Assert.AreEqual(expectedStation, Encoding.UTF8.GetString(parsedStation));
        Assert.AreEqual(expectedTenths, parsedTenths);
    }

    [TestMethod(DisplayName = "TryParseLine rejects redundant outer or inner structural whitespace, blank lines, and malformed schemas with MalformedJson.")]
    [DataRow(" {\"stationName\":\"A\",\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0} ")]
    [DataRow("\t{\"stationName\":\"A\",\"temperature\":1.0}\t")]
    [DataRow("{ \"stationName\":\"A\",\"temperature\":1.0}")]
    [DataRow("{\"stationName\" :\"A\",\"temperature\":1.0}")]
    [DataRow("{\"stationName\": \"A\",\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\" ,\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\", \"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\" :1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\": 1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0 }")]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("\t\t")]
    [DataRow(" \t ")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}{\"stationName\":\"B\",\"temperature\":2.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0} {\"stationName\":\"B\",\"temperature\":2.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}\r{\"stationName\":\"B\",\"temperature\":2.0}")]
    [DataRow("\v{\"stationName\":\"A\",\"temperature\":1.0}")]
    [DataRow("\u00A0{\"stationName\":\"A\",\"temperature\":1.0}")]
    [DataRow("[]")]
    [DataRow("\"Hamburg\"")]
    [DataRow("12.0")]
    [DataRow("true")]
    [DataRow("null")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0,}")]
    [DataRow("{\"temperature\":12.0,\"stationName\":\"Hamburg\"}")]
    [DataRow("{}")]
    [DataRow("{\"stationName\":\"A\"}")]
    [DataRow("{\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0,\"extra\":true}")]
    [DataRow("{\"stationName\":\"A\",\"stationName\":\"B\",\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0,\"temperature\":2.0}")]
    [DataRow("{\"stationName\":123,\"temperature\":1.0}")]
    [DataRow("{\"stationName\":null,\"temperature\":1.0}")]
    [DataRow("{\"stationName\":{},\"temperature\":1.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":\"1.0\"}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":null}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":true}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":01.5}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":09.1}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":-09.1}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":.1}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":-.1}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":12.}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":+1.0}")]
    public void TryParseLine_StructuralWhitespaceAndMalformedJson_ReturnsMalformedJsonWithLineNumber(string rawLine)
    {
        const long expectedLine = 17;
        byte[] line = Encoding.UTF8.GetBytes(rawLine);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        Result<AggregationError, Unit> result = _parser.TryParseLine(line, scratch, expectedLine, out _, out _);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, err.Code);
        Assert.IsTrue(err.HasLineNumber);
        Assert.AreEqual(expectedLine, err.LineNumber);
    }

    [TestMethod(DisplayName = "TryParseLine rejects empty or over-100-byte raw or unescaped station names with InvalidStationName.")]
    public void TryParseLine_InvalidStationNameLengths_ReturnsInvalidStationNameWithLineNumber()
    {
        const long expectedLine = 23;
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        string[] invalidLines =
        [
            "{\"stationName\":\"\",\"temperature\":1.0}",
            $"{{\"stationName\":\"{new string('a', 101)}\",\"temperature\":1.0}}",
            $"{{\"stationName\":\"{string.Concat(Enumerable.Repeat("\\u0041", 101))}\",\"temperature\":1.0}}",
            $"{{\"stationName\":\"{string.Concat(Enumerable.Repeat("\\u00FC", 51))}\",\"temperature\":1.0}}"
        ];

        foreach (string raw in invalidLines)
        {
            Result<AggregationError, Unit> result = _parser.TryParseLine(
                Encoding.UTF8.GetBytes(raw),
                scratch,
                expectedLine,
                out _,
                out _);

            Assert.IsTrue(result.TryGetError(out AggregationError err), $"Expected failure for {raw}");
            Assert.AreEqual(AggregationErrorCode.InvalidStationName, err.Code);
            Assert.IsTrue(err.HasLineNumber);
            Assert.AreEqual(expectedLine, err.LineNumber);
        }
    }

    [TestMethod(DisplayName = "TryParseLine rejects out-of-range, integer-only, multi-decimal, or scientific temperatures with InvalidTemperature.")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":100.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":-100.0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":12}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":-15}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":-0}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":12.34}")]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1e1}")]
    public void TryParseLine_InvalidTemperatures_ReturnsInvalidTemperatureWithLineNumber(string rawLine)
    {
        const long expectedLine = 31;
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        Result<AggregationError, Unit> result = _parser.TryParseLine(
            Encoding.UTF8.GetBytes(rawLine),
            scratch,
            expectedLine,
            out _,
            out _);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, err.Code);
        Assert.IsTrue(err.HasLineNumber);
        Assert.AreEqual(expectedLine, err.LineNumber);
    }

    [TestMethod(DisplayName = "TryParseLine returns UnexpectedFailure when unescapeScratch has fewer than 600 bytes.")]
    public void TryParseLine_UndersizedScratch_ReturnsUnexpectedFailure()
    {
        Span<byte> smallScratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes - 1];

        Result<AggregationError, Unit> result = _parser.TryParseLine(
            "{\"stationName\":\"Hamburg\",\"temperature\":12.0}"u8,
            smallScratch,
            lineNumber: 9,
            out _,
            out _);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, err.Code);
        Assert.AreEqual(9L, err.LineNumber);
    }
}
