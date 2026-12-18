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
        if (validator.IsValid(context.Request, out string failureReason))
        {
            return next(context);
        }

        WsasServiceLogMessages.UnauthorizedRequest(
            logger,
            context.Request.Method,
            context.Request.Path.Value ?? "/",
            context.TraceIdentifier,
            failureReason);

        // Advertise ApiKey challenge and close the connection so unauthorized multi-GB uploads abort immediately.
        context.Response.Headers.WWWAuthenticate = WsasServiceConstants.ApiKeyAuthScheme;
        context.Response.Headers.Connection = WsasServiceConstants.ConnectionClose;

        ProblemDetails problem = WsasErrorHttpMapper.CreateProblemDetails(
            StatusCodes.Status401Unauthorized,
            WsasServiceConstants.UnauthorizedTitle,
            failureReason,
            context.Request.Path.Value,
            context.TraceIdentifier);

        return WsasErrorHttpMapper.WriteProblemDetailsAsync(
            context,
            StatusCodes.Status401Unauthorized,
            problem,
            context.RequestAborted);
    }
}
