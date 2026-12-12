namespace WSAS.Common.Models;

public readonly record struct AggregationSummary(
    long LinesProcessed,
    int UniqueStations);
