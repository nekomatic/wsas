namespace WSAS.Service.Serialization;

/// <summary>
/// Trailing JSONL wrapper emitted by <c>/api/weather/aggregate/metrics</c> after all station lines.
/// </summary>
internal sealed record AggregateMetricsLine(AggregateResponseMetrics Metrics);

/// <summary>
/// Per-request end-to-end timing and throughput metrics combining HTTP boundary timings with core computation metrics.
/// </summary>
internal sealed record AggregateResponseMetrics(
    string CorrelationId,
    long RecordsProcessed,
    int UniqueStations,
    double PayloadDeliveryMs,
    double PayloadWallMs,
    double ParseAndAccumulateMs,
    double AvgRecordNs,
    double ResponseGenerationMs,
    double TotalSessionMs,
    double ResponseHandlingMs,
    double TotalRequestMs);
