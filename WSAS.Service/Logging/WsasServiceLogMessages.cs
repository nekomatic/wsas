using Microsoft.Extensions.Logging;
using WSAS.Common.Errors;

namespace WSAS.Service.Logging;

internal static partial class WsasServiceLogMessages
{
    [LoggerMessage(
        EventId = 2000,
        Level = LogLevel.Warning,
        Message = "Configured Authentication:ApiKey length ({Length}) is shorter than the recommended {RecommendedLength} characters.")]
    public static partial void ShortApiKeyConfigured(ILogger logger, int length, int recommendedLength);

    [LoggerMessage(
        EventId = 2001,
        Level = LogLevel.Warning,
        Message = "Rejected unauthorized request {Method} {Path} [{CorrelationId}]: {Reason}")]
    public static partial void UnauthorizedRequest(
        ILogger logger,
        string method,
        string path,
        string correlationId,
        string reason);

    [LoggerMessage(
        EventId = 2002,
        Level = LogLevel.Warning,
        Message = "Aggregation failed [{CorrelationId}] with {ErrorCode} at line {LineNumber}: {Message}")]
    public static partial void AggregationFailed(
        ILogger logger,
        string correlationId,
        AggregationErrorCode errorCode,
        long lineNumber,
        string message);

    [LoggerMessage(
        EventId = 2003,
        Level = LogLevel.Warning,
        Message = "Client disconnected or aborted stream [{CorrelationId}]: {Reason}")]
    public static partial void ClientStreamAborted(
        ILogger logger,
        string correlationId,
        string reason);

    [LoggerMessage(
        EventId = 2004,
        Level = LogLevel.Information,
        Message = "Completed aggregation request [{CorrelationId}]: lines={LinesProcessed}, uniqueStations={UniqueStations}")]
    public static partial void AggregationCompleted(
        ILogger logger,
        string correlationId,
        long linesProcessed,
        int uniqueStations);
}
