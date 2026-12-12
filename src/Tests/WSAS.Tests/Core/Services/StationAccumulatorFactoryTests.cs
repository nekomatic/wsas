using WSAS.Common.Errors;
using WSAS.Core.Configuration;
using WSAS.Core.Models;
using WSAS.Core.Services;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Tests.Core.Services;

[TestClass]
public sealed class StationAccumulatorFactoryTests
{
    [TestMethod(DisplayName = "Returns isolated IStationAccumulator instances honoring configured WsasCoreConfigurationSnapshot.")]
    public void Create_ReturnsIsolatedConfiguredInstances()
    {
        var options = new WsasCoreConfigurationSnapshot(
            initialCapacity: 2,
            maxUniqueStations: 2,
            roundingMode: MidpointRounding.ToEven);

        var factory = new StationAccumulatorFactory(new StationNameNormalizer(), options);
        using IStationAccumulator first = factory.Create();
        using IStationAccumulator second = factory.Create();

        Assert.AreNotSame(first, second);
        Assert.IsTrue(first.TryRecord("A"u8, 10, 1).TryGetValue(out _));
        Assert.IsTrue(first.TryRecord("B"u8, 20, 2).TryGetValue(out _));
        Assert.IsTrue(first.TryRecord("C"u8, 30, 3).TryGetError(out AggregationError capErr));
        Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, capErr.Code);

        // Second accumulator remains unaffected and uses ToEven rounding from options.
        Assert.AreEqual(0, second.Count);
        Assert.IsTrue(second.TryRecord("X"u8, 0, 1).TryGetValue(out _));
        Assert.IsTrue(second.TryRecord("X"u8, 1, 2).TryGetValue(out _));
        StationAggregateEntry[] entries = ResultAssertions.RequireOk(second.BuildSortedResults());
        Assert.AreEqual((short)0, entries[0].MeanTenths);
    }
}
