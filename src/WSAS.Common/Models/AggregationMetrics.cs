namespace WSAS.Common.Models;

/// <summary>
/// Per-session computation and response timing metrics captured only when metrics
/// collection is explicitly enabled for a session.
/// </summary>
public readonly record struct AggregationMetrics(
    long RecordsProcessed,
    int UniqueStations,
    double PayloadWallMs,
    double ParseAndAccumulateMs,
    double AvgRecordNs,
    double? ResponseGenerationMs,
    double? TotalSessionMs);
