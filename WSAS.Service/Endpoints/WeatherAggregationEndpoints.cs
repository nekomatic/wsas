using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Service.Logging;
using WSAS.Service.Mapping;
using WSAS.Service.Serialization;

namespace WSAS.Service.Endpoints;

internal static class WeatherAggregationEndpoints
{
    private const string JsonlContentType = "application/x-ndjson; charset=utf-8";
    private const string JsonContentType = "application/json; charset=utf-8";
    private const string ProblemContentType = "application/problem+json; charset=utf-8";

    public static WebApplication MapWeatherAggregationEndpoints(this WebApplication app)
    {
        app.MapGet("/health", HandleHealthAsync)
            .WithName("HealthCheck");

        app.MapPost("/api/weather/aggregate", HandleAggregateAsync)
            .WithName("AggregateWeatherStations");

        return app;
    }

    private static Task HandleHealthAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = JsonContentType;

        return JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            new HealthStatusResponse("healthy"),
            WsasServiceJsonContext.Default.HealthStatusResponse,
            httpContext.RequestAborted);
    }

    private static async Task HandleAggregateAsync(HttpContext httpContext)
    {
        IHttpMaxRequestBodySizeFeature? maxBodySizeFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (maxBodySizeFeature is { IsReadOnly: false })
        {
            maxBodySizeFeature.MaxRequestBodySize = null;
        }

        IWeatherAggregatorFactory aggregatorFactory = httpContext.RequestServices.GetRequiredService<IWeatherAggregatorFactory>();
        ILoggerFactory loggerFactory = httpContext.RequestServices.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger(typeof(WeatherAggregationEndpoints).FullName!);
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        await using IWeatherAggregator aggregator = aggregatorFactory.Create(correlationId);

        PipeReader reader = httpContext.Request.BodyReader;

        try
        {
            while (true)
            {
                ReadResult readResult = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = readResult.Buffer;

                if (readResult.IsCanceled)
                {
                    reader.AdvanceTo(buffer.End);
                    WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, "PipeReader canceled.");
                    await WriteErrorAsync(
                        httpContext,
                        new AggregationError(AggregationErrorCode.Canceled, "Request stream was canceled."),
                        correlationId,
                        CancellationToken.None).ConfigureAwait(false);
                    return;
                }

                Result<AggregationError, SequencePosition> pushResult = await aggregator
                    .PushAsync(buffer, isCompleted: readResult.IsCompleted, cancellationToken)
                    .ConfigureAwait(false);

                if (!pushResult.TryGetValue(out SequencePosition consumedPosition))
                {
                    reader.AdvanceTo(buffer.End);
                    pushResult.TryGetError(out AggregationError pushError);
                    WsasServiceLogMessages.AggregationFailed(
                        logger,
                        correlationId,
                        pushError.Code,
                        pushError.LineNumber,
                        pushError.Message);
                    await WriteErrorAsync(httpContext, pushError, correlationId, cancellationToken).ConfigureAwait(false);
                    return;
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (readResult.IsCompleted)
                {
                    break;
                }
            }

            Result<AggregationError, AggregationSummary> completeResult = await aggregator
                .CompleteAsync(cancellationToken)
                .ConfigureAwait(false);

            if (!completeResult.TryGetValue(out AggregationSummary summary))
            {
                completeResult.TryGetError(out AggregationError completeError);
                WsasServiceLogMessages.AggregationFailed(
                    logger,
                    correlationId,
                    completeError.Code,
                    completeError.LineNumber,
                    completeError.Message);
                await WriteErrorAsync(httpContext, completeError, correlationId, cancellationToken).ConfigureAwait(false);
                return;
            }

            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = JsonlContentType;

            Result<AggregationError, Unit> writeResult = await aggregator
                .WriteResultsAsync(httpContext.Response.BodyWriter, cancellationToken)
                .ConfigureAwait(false);

            if (writeResult.TryGetError(out AggregationError writeError))
            {
                WsasServiceLogMessages.AggregationFailed(
                    logger,
                    correlationId,
                    writeError.Code,
                    writeError.LineNumber,
                    writeError.Message);

                if (!httpContext.Response.HasStarted)
                {
                    await WriteErrorAsync(httpContext, writeError, correlationId, cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            await httpContext.Response.BodyWriter.CompleteAsync().ConfigureAwait(false);

            WsasServiceLogMessages.AggregationCompleted(
                logger,
                correlationId,
                summary.LinesProcessed,
                summary.UniqueStations);
        }
        catch (OperationCanceledException)
        {
            WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, "Request aborted or canceled.");
            if (!httpContext.Response.HasStarted)
            {
                await WriteErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Request was canceled or client disconnected."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (BadHttpRequestException ex)
        {
            WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, ex.Message);
            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = ex.StatusCode;
                httpContext.Response.ContentType = ProblemContentType;
                Microsoft.AspNetCore.Mvc.ProblemDetails problem = new()
                {
                    Status = ex.StatusCode,
                    Title = "Bad HTTP Request",
                    Detail = ex.Message,
                    Instance = httpContext.Request.Path.Value,
                };
                problem.Extensions["correlationId"] = correlationId;

                await JsonSerializer.SerializeAsync(
                    httpContext.Response.Body,
                    problem,
                    WsasServiceJsonContext.Default.ProblemDetails,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (IOException ex)
        {
            WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, ex.Message);
            if (!httpContext.Response.HasStarted)
            {
                await WriteErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Client connection terminated prematurely."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteErrorAsync(
        HttpContext httpContext,
        AggregationError error,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return;
        }

        Microsoft.AspNetCore.Mvc.ProblemDetails problem = WsasErrorHttpMapper.ToProblemDetails(
            error,
            httpContext.Request.Path.Value,
            correlationId);

        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        httpContext.Response.ContentType = ProblemContentType;

        await JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            problem,
            WsasServiceJsonContext.Default.ProblemDetails,
            cancellationToken).ConfigureAwait(false);
    }
}
