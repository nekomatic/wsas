using System.Text;
using WSAS.Core.Services.Experiments;

namespace WSAS.Tests.Core.Services.Experiments;

[TestClass]
public sealed class PipelineModelsTests
{
    [TestMethod(DisplayName = "Slices the exact UTF-8 byte segment described by ByteSlice.")]
    public void ByteSlice_Slice_ReturnsExpectedSegment()
    {
        ReadOnlySpan<byte> payload = "{\"stationName\":\"Hamburg\",\"temperature\":12.0}"u8;
        var slice = new ByteSlice(16, 7);

        string extracted = Encoding.UTF8.GetString(slice.Slice(payload));

        Assert.AreEqual("Hamburg", extracted);
    }

    [TestMethod(DisplayName = "Replaces non-positive option values with defaults when normalizing PipelineOptions.")]
    public void PipelineOptions_Normalize_AppliesDefaultsForNonPositiveValues()
    {
        PipelineOptions normalized = default(PipelineOptions).Normalize();

        Assert.AreEqual(1024, normalized.MaxLineBytes);
        Assert.AreEqual(100_000, normalized.MaxUniqueStations);
        Assert.AreEqual(1_000_000_000L, normalized.MaxRecords);

        PipelineOptions custom = new PipelineOptions(2048, 500, 10_000).Normalize();

        Assert.AreEqual(2048, custom.MaxLineBytes);
        Assert.AreEqual(500, custom.MaxUniqueStations);
        Assert.AreEqual(10_000L, custom.MaxRecords);
    }

    [TestMethod(DisplayName = "Reports HasLineNumber accurately for session-level and line-level errors.")]
    public void PipelineError_HasLineNumber_ReflectsPositiveLineNumber()
    {
        var sessionError = new PipelineError(PipelineErrorCode.Canceled, "Canceled.");
        var lineError = new PipelineError(PipelineErrorCode.MalformedJson, "Malformed.", 42);

        Assert.IsFalse(sessionError.HasLineNumber);
        Assert.IsTrue(lineError.HasLineNumber);
        Assert.AreEqual(42L, lineError.LineNumber);
    }

    [TestMethod(DisplayName = "Tracks exact min, max, sum, and count for single and all-negative readings.")]
    public void StationMeasurementState_Apply_PreservesTrueBoundsWithoutZeroBias()
    {
        StationMeasurementState state = StationMeasurementState.Create(-525);
        state.Apply(-110);
        state.Apply(-895);

        Assert.AreEqual((short)-895, state.MinTenths);
        Assert.AreEqual((short)-110, state.MaxTenths);
        Assert.AreEqual(-1530L, state.SumTenths);
        Assert.AreEqual(3L, state.Count);

        StationSummary summary = state.ToSummary("Antarctica");

        Assert.AreEqual("Antarctica", summary.StationName);
        Assert.AreEqual(-89.5m, summary.Min);
        Assert.AreEqual(-51.0m, summary.Mean);
        Assert.AreEqual(-11.0m, summary.Max);
    }

    [TestMethod(DisplayName = "Rounds fixed-point mean tenths away from zero across positive, negative, and large-count inputs.")]
    [DataRow(1L, 2L, 1L)]
    [DataRow(-1L, 2L, -1L)]
    [DataRow(3L, 2L, 2L)]
    [DataRow(-3L, 2L, -2L)]
    [DataRow(1L, 3L, 0L)]
    [DataRow(-1L, 3L, 0L)]
    [DataRow(2L, 3L, 1L)]
    [DataRow(-2L, 3L, -1L)]
    [DataRow(123_000_000_000L, 1_000_000_000L, 123L)]
    [DataRow(0L, 0L, 0L)]
    public void StationMeasurementState_RoundMeanTenths_ComputesExactRoundedValue(
        long sumTenths,
        long count,
        long expectedMeanTenths)
    {
        long actual = StationMeasurementState.RoundMeanTenths(sumTenths, count);

        Assert.AreEqual(expectedMeanTenths, actual);
    }
}
