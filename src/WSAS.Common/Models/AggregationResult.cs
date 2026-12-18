using System.Collections.Immutable;

namespace WSAS.Common.Models;

/// <summary>
/// Immutable aggregation snapshot returned by <see cref="Abstractions.IWeatherAggregator.ProcessAsync"/>.
/// </summary>
public readonly record struct AggregationResult(
    long LinesProcessed,
    ImmutableArray<StationAggregateResult> Stations)
{
    public int UniqueStations => Stations.IsDefault ? 0 : Stations.Length;
}
