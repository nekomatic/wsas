using Microsoft.Extensions.Options;
using WSAS.Common.Errors;
using WSAS.Core.Internal.Models;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Options;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace WSAS.Tests.Core.Internal.Storage;

[TestClass]
public sealed class StationAccumulatorFactoryTests
{
    [TestMethod(DisplayName = "Create returns isolated IStationAccumulator instances honoring configured WsasCoreOptions.")]
    public void Create_ReturnsIsolatedConfiguredInstances()
    {
        IOptions<WsasCoreOptions> options = MSOptions.Create(new WsasCoreOptions
        {
            InitialCapacity = 2,
            MaxUniqueStations = 2,
            RoundingMode = MidpointRounding.ToEven
        });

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
        Assert.IsTrue(second.BuildSortedResults().TryGetValue(out StationAggregateEntry[]? entries));
        Assert.AreEqual((short)0, entries[0].MeanTenths);
    }
}
