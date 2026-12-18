using WSAS.Common.Errors;

namespace WSAS.Service.Logging;

/// <summary>
/// Source-generated structured log messages for <c>WSAS.Service</c> (EventIds 2000-2015).
/// Security invariant: configured and caller-supplied API keys must never be logged by any event.
/// </summary>
internal static partial class WsasServiceLogMessages
{
    [LoggerMessage(
        EventId = 2000,
        Level = LogLevel.Warning,
        Message = "Configured Authentication:ApiKey length ({Length}) is shorter than the recommended {RecommendedLength} characters")]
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

    [LoggerMessage(
        EventId = 2005,
        Level = LogLevel.Debug,
        Message = "WebApplication built; configuring middleware and endpoints")]
    public static partial void HostPipelineBuilding(ILogger logger);

    [LoggerMessage(
        EventId = 2006,
        Level = LogLevel.Debug,
        Message = "Registered API key authentication middleware")]
    public static partial void AuthenticationMiddlewareRegistered(ILogger logger);

    [LoggerMessage(
        EventId = 2007,
        Level = LogLevel.Information,
        Message = "Mapped development OpenAPI endpoint (/openapi/v1.json)")]
    public static partial void DevelopmentOpenApiMapped(ILogger logger);

    [LoggerMessage(
        EventId = 2008,
        Level = LogLevel.Information,
        Message = "Mapped weather aggregation endpoints (/health, /api/weather/aggregate, /api/weather/aggregate/metrics)")]
    public static partial void WeatherEndpointsMapped(ILogger logger);

    [LoggerMessage(
        EventId = 2009,
        Level = LogLevel.Information,
        Message = "WSAS.Service started in {Environment} environment (header={HeaderName}, maxHeaderBytes={MaxHeaderBytes}, maxRequestBodyBytes={MaxRequestBodyBytes}, minBodyRateBytesPerSec={MinBodyRateBytesPerSec}, maxUniqueStations={MaxUniqueStations})")]
    public static partial void ServiceStarted(
        ILogger logger,
        string environment,
        string headerName,
        int maxHeaderBytes,
        long maxRequestBodyBytes,
        double minBodyRateBytesPerSec,
        int maxUniqueStations);

    [LoggerMessage(
        EventId = 2010,
        Level = LogLevel.Debug,
        Message = "WSAS.Service tuning: initialCapacity={InitialCapacity}, maxLineBytes={MaxLineBytes}, maxRecords={MaxRecords}, roundingMode={RoundingMode}, flushBatchSize={FlushBatchSize}, minBodyGracePeriodSeconds={MinBodyGracePeriodSeconds}, requestHeadersTimeoutSeconds={RequestHeadersTimeoutSeconds}, keepAliveTimeoutSeconds={KeepAliveTimeoutSeconds}, shutdownTimeoutSeconds={ShutdownTimeoutSeconds}")]
    public static partial void ServiceConfigurationDetails(
        ILogger logger,
        int initialCapacity,
        int maxLineBytes,
        long maxRecords,
        MidpointRounding roundingMode,
        int flushBatchSize,
        int minBodyGracePeriodSeconds,
        int requestHeadersTimeoutSeconds,
        int keepAliveTimeoutSeconds,
        int shutdownTimeoutSeconds);

    [LoggerMessage(
        EventId = 2011,
        Level = LogLevel.Information,
        Message = "WSAS.Service graceful shutdown initiated; draining active requests")]
    public static partial void ServiceStopping(ILogger logger);

    [LoggerMessage(
        EventId = 2012,
        Level = LogLevel.Information,
        Message = "WSAS.Service stopped")]
    public static partial void ServiceStopped(ILogger logger);

    [LoggerMessage(
        EventId = 2013,
        Level = LogLevel.Information,
        Message = "Request payload started [{CorrelationId}]")]
    public static partial void RequestPayloadStarted(ILogger logger, string correlationId);

    [LoggerMessage(
        EventId = 2014,
        Level = LogLevel.Information,
        Message = "Request payload delivered [{CorrelationId}]")]
    public static partial void RequestPayloadDelivered(ILogger logger, string correlationId);

    [LoggerMessage(
        EventId = 2015,
        Level = LogLevel.Information,
        Message = "Request timing metrics [{CorrelationId}]: payloadDeliveryMs={PayloadDeliveryMs:F3}, responseHandlingMs={ResponseHandlingMs:F3}, totalRequestMs={TotalRequestMs:F3}")]
    public static partial void RequestTimingMetrics(
        ILogger logger,
        string correlationId,
        double payloadDeliveryMs,
        double responseHandlingMs,
        double totalRequestMs);
}
