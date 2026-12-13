using Microsoft.Extensions.Logging;
using WSAS.Common.Errors;

namespace WSAS.Core.Logging;

internal static partial class WsasCoreLogMessages
{
    [LoggerMessage(
        EventId = 1000,
        Level = LogLevel.Debug,
        Message = "Created weather aggregator session {CorrelationId}")]
    internal static partial void SessionCreated(ILogger logger, string correlationId);

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message = "Completed weather aggregator session {CorrelationId}: {LinesProcessed} lines, {UniqueStations} unique stations")]
    internal static partial void SessionCompleted(
        ILogger logger,
        string correlationId,
        long linesProcessed,
        int uniqueStations);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Warning,
        Message = "Weather aggregator session {CorrelationId} faulted with {ErrorCode} at line {LineNumber}: {ErrorMessage}")]
    internal static partial void SessionFailed(
        ILogger logger,
        string correlationId,
        AggregationErrorCode errorCode,
        long lineNumber,
        string errorMessage);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Debug,
        Message = "Wrote {UniqueStations} station aggregates for session {CorrelationId}")]
    internal static partial void ResultsWritten(ILogger logger, string correlationId, int uniqueStations);

    [LoggerMessage(
        EventId = 1004,
        Level = LogLevel.Debug,
        Message = "Disposed weather aggregator session {CorrelationId}")]
    internal static partial void SessionDisposed(ILogger logger, string correlationId);

    [LoggerMessage(
        EventId = 1005,
        Level = LogLevel.Error,
        Message = "Unexpected failure in weather aggregator session {CorrelationId}")]
    internal static partial void UnexpectedFailure(ILogger logger, string correlationId, Exception exception);

    [LoggerMessage(
        EventId = 1006,
        Level = LogLevel.Warning,
        Message = "Performance metrics collection is enabled for session {CorrelationId}; service throughput may be slightly degraded")]
    internal static partial void SessionMetricsEnabledWarning(ILogger logger, string correlationId);

    [LoggerMessage(
        EventId = 1007,
        Level = LogLevel.Information,
        Message = "Session {CorrelationId} computation metrics: records={RecordsProcessed}, payloadWallMs={PayloadWallMs:F3}, parseAndAccumulateMs={ParseAndAccumulateMs:F3}, avgRecordNs={AvgRecordNs:F1}")]
    internal static partial void SessionComputationMetrics(
        ILogger logger,
        string correlationId,
        long recordsProcessed,
        double payloadWallMs,
        double parseAndAccumulateMs,
        double avgRecordNs);

    [LoggerMessage(
        EventId = 1008,
        Level = LogLevel.Information,
        Message = "Session {CorrelationId} response metrics: uniqueStations={UniqueStations}, responseGenerationMs={ResponseGenerationMs:F3}, totalSessionMs={TotalSessionMs:F3}")]
    internal static partial void SessionResponseMetrics(
        ILogger logger,
        string correlationId,
        int uniqueStations,
        double responseGenerationMs,
        double totalSessionMs);
}
