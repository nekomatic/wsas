using Microsoft.Extensions.Logging;
using WSAS.Common.Errors;
using WSAS.Core.Errors;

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

    // EventId 1008 is retired (previously response metrics, now owned by WSAS.Service).

    [LoggerMessage(
        EventId = 1009,
        Level = LogLevel.Information,
        Message = "Initialized WSAS.Core aggregator factory: initialCapacity={InitialCapacity}, maxUniqueStations={MaxUniqueStations}, maxLineBytes={MaxLineBytes}, maxRecords={MaxRecords}, maxActiveSessions={MaxActiveSessions}, roundingMode={RoundingMode}")]
    internal static partial void CoreFactoryInitialized(
        ILogger logger,
        int initialCapacity,
        int maxUniqueStations,
        int maxLineBytes,
        long maxRecords,
        int maxActiveSessions,
        MidpointRounding roundingMode);

    [LoggerMessage(
        EventId = 1010,
        Level = LogLevel.Warning,
        Message = "Rejected weather aggregator session admission for {CorrelationId} with {InternalCode}: {DiagnosticMessage}")]
    internal static partial void SessionAdmissionRejected(
        ILogger logger,
        string correlationId,
        CoreSessionErrorCode internalCode,
        string diagnosticMessage);

    [LoggerMessage(
        EventId = 1011,
        Level = LogLevel.Warning,
        Message = "Rejected illegal session transition for {CorrelationId} in state {CurrentState} with {InternalCode}: {DiagnosticMessage}")]
    internal static partial void IllegalSessionTransition(
        ILogger logger,
        string correlationId,
        string currentState,
        CoreSessionErrorCode internalCode,
        string diagnosticMessage);

    [LoggerMessage(
        EventId = 1012,
        Level = LogLevel.Warning,
        Message = "Weather aggregator session {CorrelationId} faulted due to transport interruption ({ExceptionType}): {ErrorMessage}")]
    internal static partial void SessionTransportInterrupted(
        ILogger logger,
        string correlationId,
        string exceptionType,
        string errorMessage);

    [LoggerMessage(
        EventId = 1013,
        Level = LogLevel.Error,
        Message = "Failed to initialize WSAS.Core aggregator factory: {DiagnosticMessage}")]
    internal static partial void CoreInitializationFailed(
        ILogger logger,
        string diagnosticMessage);
}
