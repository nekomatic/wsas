using Microsoft.AspNetCore.Mvc;
using WSAS.Common.Errors;
using WSAS.Service.Configuration;
using WSAS.Service.Logging;
using WSAS.Service.Mapping;

namespace WSAS.Service.Endpoints;

/// <summary>
/// Logs aggregation and transport-abort failures and writes correlated RFC 9457 ProblemDetails responses.
/// All methods tail-return <see cref="Task"/> directly without an <c>async</c> state machine.
/// </summary>
internal static class WeatherAggregationErrorHandler
{
    /// <summary>Logs an <see cref="AggregationError"/> (EventId 2002) and writes its mapped HTTP error response.</summary>
    public static Task FailWithAggregationErrorAsync(
        HttpContext httpContext,
        ILogger logger,
        string correlationId,
        AggregationError error,
        CancellationToken cancellationToken)
    {
        WsasServiceLogMessages.AggregationFailed(
            logger,
            correlationId,
            error.Code,
            error.LineNumber,
            error.Message);

        return WsasErrorHttpMapper.WriteAggregationErrorAsync(httpContext, error, correlationId, cancellationToken);
    }

    /// <summary>
    /// Logs a client abort or transport exception (EventId 2003) and writes a best-effort ProblemDetails response.
    /// </summary>
    /// <remarks>
    /// Passes <see cref="CancellationToken.None"/> to the response write so ProblemDetails can still flush
    /// if response headers have not been sent while <see cref="HttpContext.RequestAborted"/> is already signaled.
    /// </remarks>
    public static Task HandleStreamAbortAsync(
        HttpContext httpContext,
        ILogger logger,
        string correlationId,
        Exception exception)
    {
        // BadHttpRequestException derives from IOException and is intentionally rethrown by WSAS.Core
        // so Kestrel's authoritative status code (e.g., 413 Payload Too Large, 408 Request Timeout) is preserved.
        return exception switch
        {
            BadHttpRequestException badRequest => WriteBadHttpRequestAsync(httpContext, logger, correlationId, badRequest),

            OperationCanceledException => WriteStreamAbortedAsync(
                httpContext,
                logger,
                correlationId,
                logReason: "Request aborted or canceled.",
                clientMessage: "Request was canceled or client disconnected."),

            _ => WriteStreamAbortedAsync(
                httpContext,
                logger,
                correlationId,
                logReason: exception.Message,
                clientMessage: "Client connection terminated prematurely.")
        };
    }

    private static Task WriteBadHttpRequestAsync(
        HttpContext httpContext,
        ILogger logger,
        string correlationId,
        BadHttpRequestException ex)
    {
        WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, ex.Message);

        ProblemDetails problem = WsasErrorHttpMapper.CreateProblemDetails(
            ex.StatusCode,
            WsasServiceConstants.BadHttpRequestTitle,
            ex.Message,
            httpContext.Request.Path.Value,
            correlationId);

        return WsasErrorHttpMapper.WriteProblemDetailsAsync(httpContext, ex.StatusCode, problem, CancellationToken.None);
    }

    private static Task WriteStreamAbortedAsync(
        HttpContext httpContext,
        ILogger logger,
        string correlationId,
        string logReason,
        string clientMessage)
    {
        WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, logReason);

        return WsasErrorHttpMapper.WriteAggregationErrorAsync(
            httpContext,
            new AggregationError(AggregationErrorCode.Canceled, clientMessage),
            correlationId,
            CancellationToken.None);
    }
}
