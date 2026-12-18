using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments;

namespace WSAS.Tests.Core.Services.Experiments;

[TestClass]
public sealed class ExperimentalStationStoreTests
{
    [TestMethod(DisplayName = "Aggregates readings case-insensitively and emits summaries sorted alphabetically by station name.")]
    public void RecordReading_MultipleStations_AggregatesAndSortsAlphabetically()
    {
        var store = new ExperimentalStationStore(maxUniqueStations: 10, initialCapacity: 2);

        Assert.IsTrue(store.RecordReading("Zurich".AsSpan(), 100, 1).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("Hamburg".AsSpan(), -50, 2).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("HAMBURG".AsSpan(), 150, 3).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("Amsterdam".AsSpan(), 20, 4).TryGetValue(out _));

        StationSummary[] summaries = store.BuildSortedSummaries();

        Assert.AreEqual(3, summaries.Length);

        Assert.AreEqual("Amsterdam", summaries[0].StationName);
        Assert.AreEqual(2.0m, summaries[0].Min);
        Assert.AreEqual(2.0m, summaries[0].Mean);
        Assert.AreEqual(2.0m, summaries[0].Max);

        Assert.AreEqual("Hamburg", summaries[1].StationName);
        Assert.AreEqual(-5.0m, summaries[1].Min);
        Assert.AreEqual(5.0m, summaries[1].Mean);
        Assert.AreEqual(15.0m, summaries[1].Max);

        Assert.AreEqual("Zurich", summaries[2].StationName);
        Assert.AreEqual(10.0m, summaries[2].Min);
        Assert.AreEqual(10.0m, summaries[2].Mean);
        Assert.AreEqual(10.0m, summaries[2].Max);
    }

    [TestMethod(DisplayName = "Returns StationLimitExceeded error when adding a new station beyond configured capacity while allowing updates to existing stations.")]
    public void LocateOrCreateSlot_ExceedsCapacity_ReturnsStationLimitExceeded()
    {
        var store = new ExperimentalStationStore(maxUniqueStations: 2, initialCapacity: 2);

        Assert.IsTrue(store.LocateOrCreateSlot("Alpha".AsSpan(), 10, 1, out bool createdA).TryGetValue(out int slotA));
        Assert.IsTrue(createdA);

        Assert.IsTrue(store.LocateOrCreateSlot("Beta".AsSpan(), 20, 2, out bool createdB).TryGetValue(out _));
        Assert.IsTrue(createdB);

        // Existing station still succeeds at full capacity.
        Assert.IsTrue(store.LocateOrCreateSlot("Alpha".AsSpan(), 30, 3, out bool createdAgain).TryGetValue(out int slotA2));
        Assert.IsFalse(createdAgain);
        Assert.AreEqual(slotA, slotA2);
        store.ApplyReading(slotA2, 30);

        // New third station fails with StationLimitExceeded.
        Result<PipelineError, int> overflow = store.LocateOrCreateSlot("Gamma".AsSpan(), 40, 4, out bool createdGamma);
        Assert.IsFalse(createdGamma);
        Assert.IsTrue(overflow.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.StationLimitExceeded, error.Code);
        Assert.AreEqual(4L, error.LineNumber);

        StationSummary[] summaries = store.BuildSortedSummaries();
        Assert.AreEqual(2, summaries.Length);
        Assert.AreEqual(2.0m, summaries[0].Mean);
    }
}
