namespace WSAS.Service.Configuration;

/// <summary>
/// Centralizes HTTP protocol literals, route paths, ProblemDetails extension keys,
/// and host configuration constants shared across <c>WSAS.Service</c>.
/// </summary>
internal static class WsasServiceConstants
{
    /// <summary>Directory path for Docker/Kubernetes mounted secrets.</summary>
    public const string ContainerSecretsDirectory = "/run/secrets";

    /// <summary>Configuration section path for console logger runtime overrides.</summary>
    public const string ConsoleLoggingSection = "Logging:Console";

    /// <summary>Console logging configuration key selecting the formatter ("json" or "simple").</summary>
    public const string ConsoleFormatterNameKey = "FormatterName";

    /// <summary>Console logging configuration key selecting the stderr log-level threshold.</summary>
    public const string ConsoleStderrThresholdKey = "LogToStandardErrorThreshold";

    /// <summary>UTC ISO-8601 timestamp format for structured JSON console logs.</summary>
    public const string JsonTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    /// <summary>UTC ISO-8601 timestamp format with trailing space for single-line simple console logs.</summary>
    public const string SimpleTimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";

    /// <summary>HTTP route for the authenticated health check endpoint.</summary>
    public const string HealthRoute = "/health";

    /// <summary>HTTP route for the standard streaming aggregation endpoint.</summary>
    public const string AggregateRoute = "/api/weather/aggregate";

    /// <summary>HTTP route for the instrumented streaming aggregation endpoint.</summary>
    public const string AggregateMetricsRoute = "/api/weather/aggregate/metrics";

    /// <summary>Health check response status literal.</summary>
    public const string HealthyStatusValue = "healthy";

    /// <summary>UTF-8 JSON Lines (NDJSON) content type for aggregation responses.</summary>
    public const string JsonlContentType = "application/x-ndjson; charset=utf-8";

    /// <summary>UTF-8 JSON content type for health responses.</summary>
    public const string JsonContentType = "application/json; charset=utf-8";

    /// <summary>RFC 9457 ProblemDetails JSON content type for error responses.</summary>
    public const string ProblemContentType = "application/problem+json; charset=utf-8";

    /// <summary>Authentication scheme advertised in 401 WWW-Authenticate headers.</summary>
    public const string ApiKeyAuthScheme = "ApiKey";

    /// <summary>HTTP Connection header value used to terminate rejected or oversized connections early.</summary>
    public const string ConnectionClose = "close";

    /// <summary>RFC 9457 title for 401 authentication failures.</summary>
    public const string UnauthorizedTitle = "Unauthorized";

    /// <summary>RFC 9457 title for Kestrel BadHttpRequestException failures.</summary>
    public const string BadHttpRequestTitle = "Bad HTTP Request";

    /// <summary>ProblemDetails extension key carrying the WSAS error code name.</summary>
    public const string ErrorCodeExtensionKey = "errorCode";

    /// <summary>ProblemDetails extension key carrying the request correlation identifier.</summary>
    public const string CorrelationIdExtensionKey = "correlationId";

    /// <summary>ProblemDetails extension key carrying the 1-based offending JSONL line number.</summary>
    public const string LineNumberExtensionKey = "lineNumber";

    /// <summary>Single LF byte terminating every JSONL output record.</summary>
    public const byte NewlineByte = (byte)'\n';
}
