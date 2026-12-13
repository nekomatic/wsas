namespace WSAS.Service.Serialization;

internal sealed record AggregateMetricsLine(AggregateResponseMetrics Metrics);

internal sealed record AggregateResponseMetrics(
    string CorrelationId,
    long RecordsProcessed,
    int UniqueStations,
    double PayloadDeliveryMs,
    double PayloadWallMs,
    double ParseAndAccumulateMs,
    double AvgRecordNs,
    double? ResponseGenerationMs,
    double? TotalSessionMs,
    double ResponseHandlingMs,
    double TotalRequestMs);
