using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using WSAS.Service.Auth;
using WSAS.Service.Logging;
using WSAS.Service.Serialization;

namespace WSAS.Service.Middleware;

internal sealed class ApiKeyAuthenticationMiddleware(
    RequestDelegate next,
    ApiKeyValidator validator,
    ILogger<ApiKeyAuthenticationMiddleware> logger)
{
    private const string ProblemContentType = "application/problem+json; charset=utf-8";

    public async Task InvokeAsync(HttpContext context)
    {
        if (validator.IsValid(context.Request, out string failureReason))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        WsasServiceLogMessages.UnauthorizedRequest(
            logger,
            context.Request.Method,
            context.Request.Path.Value ?? "/",
            context.TraceIdentifier,
            failureReason);

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "ApiKey";
        context.Response.Headers.Connection = "close";
        context.Response.ContentType = ProblemContentType;

        // ReSharper disable once UseObjectOrCollectionInitializer
        ProblemDetails problem = new()
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = "Unauthorized",
            Detail = failureReason,
            Instance = context.Request.Path.Value,
        };
        problem.Extensions["correlationId"] = context.TraceIdentifier;

        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            problem,
            WsasServiceJsonContext.Default.ProblemDetails,
            context.RequestAborted).ConfigureAwait(false);
    }
}
