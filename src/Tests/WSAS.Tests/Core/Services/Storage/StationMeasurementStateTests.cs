using WSAS.Common.Models;
using WSAS.Core.Services.Storage;

namespace WSAS.Tests.Core.Services.Storage;

[TestClass]
public sealed class StationMeasurementStateTests
{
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

        StationAggregateResult summary = state.ToSummary("Antarctica");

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
    public void StationMeasurementState_RoundMeanTenths_AwayFromZero_ComputesExactRoundedValue(
        long sumTenths,
        long count,
        long expectedMeanTenths)
    {
        long actual = StationMeasurementState.RoundMeanTenths(sumTenths, count, MidpointRounding.AwayFromZero);

        Assert.AreEqual(expectedMeanTenths, actual);
    }

    [TestMethod(DisplayName = "Rounds fixed-point midpoint ties to even when MidpointRounding.ToEven is selected.")]
    [DataRow(1L, 2L, 0L)]
    [DataRow(-1L, 2L, 0L)]
    [DataRow(3L, 2L, 2L)]
    [DataRow(-3L, 2L, -2L)]
    [DataRow(5L, 2L, 2L)]
    [DataRow(7L, 2L, 4L)]
    public void StationMeasurementState_RoundMeanTenths_ToEven_ComputesBankersRoundedValue(
        long sumTenths,
        long count,
        long expectedMeanTenths)
    {
        long actual = StationMeasurementState.RoundMeanTenths(sumTenths, count, MidpointRounding.ToEven);

        Assert.AreEqual(expectedMeanTenths, actual);
    }
}
