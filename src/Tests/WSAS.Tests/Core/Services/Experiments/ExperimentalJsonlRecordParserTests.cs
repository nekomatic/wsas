using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments;

namespace WSAS.Tests.Core.Services.Experiments;

[TestClass]
public sealed class ExperimentalJsonlRecordParserTests
{
    [TestMethod(DisplayName = "Extracts raw unescaped station name and temperature slices from a valid compact JSON object.")]
    public void Parse_ValidUnescapedObject_ReturnsExactRawSlices()
    {
        byte[] payload = "{\"stationName\":\"Hamburg\",\"temperature\":12.0}"u8.ToArray();

        Result<PipelineError, RawRecordSlices> result = ExperimentalJsonlRecordParser.Parse(payload, 1);

        Assert.IsTrue(result.TryGetValue(out RawRecordSlices slices));
        Assert.IsFalse(slices.StationNameIsEscaped);
        Assert.AreEqual("Hamburg", Encoding.UTF8.GetString(slices.StationNameRaw.Slice(payload)));
        Assert.AreEqual("12.0", Encoding.UTF8.GetString(slices.TemperatureRaw.Slice(payload)));
    }

    [TestMethod(DisplayName = "Extracts raw escaped station name slice without decoding escapes.")]
    public void Parse_EscapedStationName_PreservesRawPayloadAndFlagsEscaped()
    {
        byte[] payload = "{\"stationName\":\"M\\u00fcnchen\",\"temperature\":-4.5}"u8.ToArray();

        Result<PipelineError, RawRecordSlices> result = ExperimentalJsonlRecordParser.Parse(payload, 2);

        Assert.IsTrue(result.TryGetValue(out RawRecordSlices slices));
        Assert.IsTrue(slices.StationNameIsEscaped);
        Assert.AreEqual("M\\u00fcnchen", Encoding.UTF8.GetString(slices.StationNameRaw.Slice(payload)));
        Assert.AreEqual("-4.5", Encoding.UTF8.GetString(slices.TemperatureRaw.Slice(payload)));
    }

    [TestMethod(DisplayName = "Rejects empty station name and oversized unescaped station name with InvalidStationName.")]
    public void Parse_StationNameOutOfBounds_ReturnsInvalidStationName()
    {
        byte[] emptyStation = "{\"stationName\":\"\",\"temperature\":10.0}"u8.ToArray();
        Result<PipelineError, RawRecordSlices> emptyResult = ExperimentalJsonlRecordParser.Parse(emptyStation, 3);

        Assert.IsTrue(emptyResult.TryGetError(out PipelineError emptyError));
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, emptyError.Code);
        Assert.AreEqual(3L, emptyError.LineNumber);

        string tooLong = new string('a', 101);
        byte[] oversized = Encoding.UTF8.GetBytes($"{{\"stationName\":\"{tooLong}\",\"temperature\":10.0}}");
        Result<PipelineError, RawRecordSlices> oversizedResult = ExperimentalJsonlRecordParser.Parse(oversized, 4);

        Assert.IsTrue(oversizedResult.TryGetError(out PipelineError oversizedError));
        Assert.AreEqual(PipelineErrorCode.InvalidStationName, oversizedError.Code);
        Assert.AreEqual(4L, oversizedError.LineNumber);
    }

    [TestMethod(DisplayName = "Converts malformed JSON, wrong property order, and trailing tokens into MalformedJson errors without throwing.")]
    [DataRow("")]
    [DataRow("{bad json")]
    [DataRow("{\"temperature\":12.0,\"stationName\":\"Hamburg\"}")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0} extra")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0,\"extra\":1}")]
    public void Parse_MalformedOrUnexpectedSchema_ReturnsMalformedJson(string rawJson)
    {
        byte[] payload = Encoding.UTF8.GetBytes(rawJson);

        Result<PipelineError, RawRecordSlices> result = ExperimentalJsonlRecordParser.Parse(payload, 7);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.MalformedJson, error.Code);
        Assert.AreEqual(7L, error.LineNumber);
    }
}
