using Microsoft.AspNetCore.Mvc;
using WSAS.Service.Auth;
using WSAS.Service.Configuration;
using WSAS.Service.Logging;
using WSAS.Service.Mapping;

namespace WSAS.Service.Middleware;

/// <summary>
/// Authenticates every incoming HTTP request via <see cref="ApiKeyValidator"/> before any endpoint
/// reads from the request body stream.
/// </summary>
/// <remarks>
/// <see cref="InvokeAsync"/> intentionally omits the <c>async</c> modifier and tail-returns the downstream
/// <see cref="Task"/> directly. Validation is purely synchronous, no <c>using</c>/<c>try</c>/<c>AsyncLocal</c>
/// scopes are held across awaits, and avoiding an <c>AsyncTaskMethodBuilder</c> state machine eliminates
/// per-request overhead while preserving constant-time key verification and early 401 rejection.
/// </remarks>
internal sealed class ApiKeyAuthenticationMiddleware(
    RequestDelegate next,
    ApiKeyValidator validator,
    ILogger<ApiKeyAuthenticationMiddleware> logger)
{
    public Task InvokeAsync(HttpContext context)
    {
        // Validate the API key in constant time before any endpoint touches the request body;
        // on success, hand off directly to the next middleware without creating an async state machine.
        if (validator.IsValid(context.Request, out string failureReason))
        {
            return next(context);
        }

        // Record the rejected attempt with correlation ID and sanitized reason only (never log header/key values).
        WsasServiceLogMessages.UnauthorizedRequest(
            logger,
            context.Request.Method,
            context.Request.Path.Value ?? "/",
            context.TraceIdentifier,
            failureReason);

        // RFC 9110 requires WWW-Authenticate on 401 responses to identify the expected authentication scheme.
        context.Response.Headers.WWWAuthenticate = WsasServiceConstants.ApiKeyAuthScheme;

        // Signal connection termination so unauthorized callers streaming multi-GB payloads stop transmitting immediately.
        context.Response.Headers.Connection = WsasServiceConstants.ConnectionClose;

        // Build a correlated RFC 9457 ProblemDetails payload describing the authentication failure.
        ProblemDetails problem = WsasErrorHttpMapper.CreateProblemDetails(
            StatusCodes.Status401Unauthorized,
            WsasServiceConstants.UnauthorizedTitle,
            failureReason,
            context.Request.Path.Value,
            context.TraceIdentifier);

        // Short-circuit the pipeline by tail-returning the AOT-serialized 401 ProblemDetails write task.
        return WsasErrorHttpMapper.WriteProblemDetailsAsync(
            context,
            StatusCodes.Status401Unauthorized,
            problem,
            context.RequestAborted);
    }
}
