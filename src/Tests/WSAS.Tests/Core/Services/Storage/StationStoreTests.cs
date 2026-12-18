using System.Collections.Immutable;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Primitives;
using WSAS.Core.Services.Storage;

namespace WSAS.Tests.Core.Services.Storage;

[TestClass]
public sealed class StationStoreTests
{
    [TestMethod(DisplayName = "Aggregates readings case-insensitively and emits immutable summaries sorted alphabetically by station name.")]
    public void RecordReading_MultipleStations_AggregatesAndSortsAlphabetically()
    {
        var store = new StationStore(maxUniqueStations: 10, initialCapacity: 2);

        Assert.IsTrue(store.RecordReading("Zurich".AsSpan(), 100, 1).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("Hamburg".AsSpan(), -50, 2).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("HAMBURG".AsSpan(), 150, 3).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("Amsterdam".AsSpan(), 20, 4).TryGetValue(out _));

        ImmutableArray<StationAggregateResult> summaries = store.BuildSortedSummaries();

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
    public void RecordReading_ExceedsCapacity_ReturnsStationLimitExceeded()
    {
        var store = new StationStore(maxUniqueStations: 2, initialCapacity: 2);

        Assert.IsTrue(store.RecordReading("Alpha".AsSpan(), 10, 1).TryGetValue(out _));
        Assert.IsTrue(store.RecordReading("Beta".AsSpan(), 20, 2).TryGetValue(out _));
        Assert.AreEqual(2, store.Count);

        // Existing station still succeeds at full capacity.
        Assert.IsTrue(store.RecordReading("Alpha".AsSpan(), 30, 3).TryGetValue(out _));
        Assert.AreEqual(2, store.Count);

        // New third station fails with StationLimitExceeded.
        Result<PipelineError, Unit> overflow = store.RecordReading("Gamma".AsSpan(), 40, 4);
        Assert.IsTrue(overflow.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.StationLimitExceeded, error.Code);
        Assert.AreEqual(4L, error.LineNumber);
        Assert.AreEqual(2, store.Count);

        ImmutableArray<StationAggregateResult> summaries = store.BuildSortedSummaries();
        Assert.AreEqual(2, summaries.Length);
        Assert.AreEqual(2.0m, summaries[0].Mean);
    }

    [TestMethod(DisplayName = "Returns InternalInvariantViolation when RecordReading receives an empty normalized span.")]
    public void RecordReading_EmptySpan_ReturnsInternalInvariantViolation()
    {
        var store = new StationStore();

        Result<PipelineError, Unit> result = store.RecordReading(ReadOnlySpan<char>.Empty, 10, 3);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.InternalInvariantViolation, error.Code);
        Assert.AreEqual(0, store.Count);
    }
}
