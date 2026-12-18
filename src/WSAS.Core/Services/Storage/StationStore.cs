using System.Collections.Immutable;
using System.Runtime.InteropServices;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Configuration;
using WSAS.Core.Services.Primitives;

namespace WSAS.Core.Services.Storage;

// Per-stream, single-threaded accumulator (one isolated instance per active request; no locking needed).
//
// Why both _stations and _lookup exist:
// - _stations is the sole backing Dictionary on the managed heap (O(unique stations) heap, O(1) stack).
// - _lookup is NOT a second hash table; it is a 1-pointer AlternateLookup<ReadOnlySpan<char>> view over
//   _stations cached once in the constructor. It enables zero-allocation ReadOnlySpan<char> lookups on the
//   hot path (allocating a string key only once per unique station rather than once per record across up to
//   1,000,000,000 rows) and avoids repeating the IAlternateEqualityComparer check on every call.
//
// Cardinality, concurrency, and hardware assumptions:
// - At ~1,000 unique stations, each store stays small (~120-150 KB, off the 85 KB LOH), so even at the
//   default 1,024 MaxActiveSessions total accumulator memory remains modest (~150-260 MB).
// - Although a single up-to-1B-record pipeline run is computationally heavy, incoming network bandwidth is
//   assumed to be the primary limiting factor so the CPU can keep up across concurrent streams.
// - The exact limit on concurrent active accumulators (Wsas:Core:MaxActiveSessions) and unique stations
//   (Wsas:Core:MaxUniqueStations) must be tuned to the target host's hardware capabilities (RAM, CPU cores,
//   and network bandwidth).
internal sealed class StationStore
{
    private readonly int _maxUniqueStations;
    private readonly Dictionary<string, StationMeasurementState> _stations;
    private readonly Dictionary<string, StationMeasurementState>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    public StationStore(
        int maxUniqueStations = PipelineConstants.DefaultMaxUniqueStations,
        int initialCapacity = PipelineConstants.DefaultInitialStationCapacity)
    {
        _maxUniqueStations = maxUniqueStations > 0
            ? maxUniqueStations
            : PipelineConstants.DefaultMaxUniqueStations;

        int capacity = Math.Min(
            Math.Max(initialCapacity, PipelineConstants.MinInitialStationCapacity),
            _maxUniqueStations);

        _stations = new Dictionary<string, StationMeasurementState>(capacity, StringComparer.OrdinalIgnoreCase);
        _lookup = _stations.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    public int Count => _stations.Count;

    public Result<PipelineError, Unit> RecordReading(
        ReadOnlySpan<char> normalizedStationName,
        short temperatureTenths,
        long lineNumber)
    {
        if (normalizedStationName.IsEmpty)
            return PipelineResult.InternalInvariantViolation<Unit>("Normalized station name cannot be empty.", lineNumber);

        if (_stations.Count >= _maxUniqueStations && !_lookup.ContainsKey(normalizedStationName))
            return PipelineResult.StationLimitExceeded<Unit>($"Unique station count exceeds configured limit of {_maxUniqueStations}.", lineNumber);

        // Bind a ref directly to the dictionary slot (single lookup, zero string alloc on hit) so struct mutations
        // happen in place without copying; do not mutate/resize _stations while holding this ref.
        ref StationMeasurementState state = ref CollectionsMarshal.GetValueRefOrAddDefault(_lookup, normalizedStationName, out bool exists);

        if (exists)
            state.Apply(temperatureTenths);
        else
            state = StationMeasurementState.Create(temperatureTenths);

        return PipelineResult.Ok();
    }

    public ImmutableArray<StationAggregateResult> BuildSortedSummaries(
        MidpointRounding roundingMode = MidpointRounding.AwayFromZero)
    {
        if (_stations.Count == 0)
            return ImmutableArray<StationAggregateResult>.Empty;

        var summaries = new StationAggregateResult[_stations.Count];
        int index = 0;
        foreach (KeyValuePair<string, StationMeasurementState> entry in _stations)
        {
            summaries[index] = entry.Value.ToSummary(entry.Key, roundingMode);
            index++;
        }

        Array.Sort(summaries, static (left, right) => string.CompareOrdinal(left.StationName, right.StationName));
        return ImmutableCollectionsMarshal.AsImmutableArray(summaries);
    }
}
