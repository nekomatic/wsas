using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Service.Configuration;
using WSAS.Service.Logging;
using WSAS.Service.Mapping;
using WSAS.Service.Serialization;

namespace WSAS.Service.Endpoints;

/// <summary>
/// Maps health and streaming weather-station aggregation endpoints using AOT-safe <see cref="RequestDelegate"/> handlers.
/// </summary>
internal static class WeatherAggregationEndpoints
{
    private sealed record EndpointServices(
        IWeatherAggregatorFactory AggregatorFactory,
        JsonlResultWriter ResultWriter,
        ILogger Logger);

    private readonly record struct RequestTimingContext(
        bool Enabled,
        long RequestStartTicks,
        long PayloadDeliveredTicks);

    /// <summary>
    /// Resolves singleton endpoint dependencies once at startup and binds all service routes.
    /// </summary>
    public static WebApplication MapWeatherAggregationEndpoints(this WebApplication app)
    {
        var services = new EndpointServices(
            app.Services.GetRequiredService<IWeatherAggregatorFactory>(),
            app.Services.GetRequiredService<JsonlResultWriter>(),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WeatherAggregationEndpoints).FullName!));

        app.MapGet(WsasServiceConstants.HealthRoute, HandleHealthAsync)
            .WithName("HealthCheck");

        app.MapPost(
                WsasServiceConstants.AggregateRoute,
                httpContext => HandleAggregateAsync(httpContext, services, includeResponseMetrics: false))
            .WithName("AggregateWeatherStations");

        app.MapPost(
                WsasServiceConstants.AggregateMetricsRoute,
                httpContext => HandleAggregateAsync(httpContext, services, includeResponseMetrics: true))
            .WithName("AggregateWeatherStationsWithMetrics");

        return app;
    }

    private static Task HandleHealthAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = WsasServiceConstants.JsonContentType;

        return JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            new HealthStatusResponse(WsasServiceConstants.HealthyStatusValue),
            WsasServiceJsonContext.Default.HealthStatusResponse,
            httpContext.RequestAborted);
    }

    private static async Task HandleAggregateAsync(
        HttpContext httpContext,
        EndpointServices services,
        bool includeResponseMetrics)
    {
        long requestStartTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        WsasServiceLogMessages.RequestPayloadStarted(services.Logger, correlationId);

        // 1. Acquire a correlated aggregation session from the isolated core factory.
        Result<AggregationError, IWeatherAggregator> createResult =
            services.AggregatorFactory.Create(correlationId, enableMetrics: includeResponseMetrics);

        if (!createResult.TryGetValue(out IWeatherAggregator? aggregator))
        {
            createResult.TryGetError(out AggregationError createError);
            await FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, createError, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await using (aggregator)
        {
            try
            {
                // 2. Stream and aggregate the incoming JSONL payload directly from Kestrel's PipeReader.
                Result<AggregationError, AggregationResult> processResult = await aggregator
                    .ProcessAsync(httpContext.Request.BodyReader, cancellationToken)
                    .ConfigureAwait(false);

                if (!processResult.TryGetValue(out AggregationResult aggregationResult))
                {
                    processResult.TryGetError(out AggregationError processError);
                    await FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, processError, cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                long payloadDeliveredTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
                WsasServiceLogMessages.RequestPayloadDelivered(services.Logger, correlationId);

                // 3. Stream sorted JSONL station aggregates (plus optional trailing metrics) to the response PipeWriter.
                var timing = new RequestTimingContext(includeResponseMetrics, requestStartTicks, payloadDeliveredTicks);
                await WriteResultsAsync(httpContext, services, aggregator, aggregationResult, timing, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Pass CancellationToken.None so best-effort ProblemDetails can still flush if headers have not been sent.
                WsasServiceLogMessages.ClientStreamAborted(services.Logger, correlationId, "Request aborted or canceled.");
                await WsasErrorHttpMapper.WriteAggregationErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Request was canceled or client disconnected."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (BadHttpRequestException ex)
            {
                // BadHttpRequestException derives from IOException and is intentionally rethrown by WSAS.Core
                // so Kestrel's authoritative status code (e.g., 413 Payload Too Large, 408 Request Timeout) is preserved.
                WsasServiceLogMessages.ClientStreamAborted(services.Logger, correlationId, ex.Message);
                ProblemDetails problem = WsasErrorHttpMapper.CreateProblemDetails(
                    ex.StatusCode,
                    WsasServiceConstants.BadHttpRequestTitle,
                    ex.Message,
                    httpContext.Request.Path.Value,
                    correlationId);

                await WsasErrorHttpMapper.WriteProblemDetailsAsync(httpContext, ex.StatusCode, problem, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                WsasServiceLogMessages.ClientStreamAborted(services.Logger, correlationId, ex.Message);
                await WsasErrorHttpMapper.WriteAggregationErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Client connection terminated prematurely."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteResultsAsync(
        HttpContext httpContext,
        EndpointServices services,
        IWeatherAggregator aggregator,
        AggregationResult aggregationResult,
        RequestTimingContext timing,
        CancellationToken cancellationToken)
    {
        string correlationId = httpContext.TraceIdentifier;
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = WsasServiceConstants.JsonlContentType;

        long responseStartTicks = timing.Enabled ? Stopwatch.GetTimestamp() : 0;
        Result<AggregationError, Unit> writeResult = await services.ResultWriter
            .WriteAsync(aggregationResult.Stations, httpContext.Response.BodyWriter, cancellationToken)
            .ConfigureAwait(false);

        if (writeResult.TryGetError(out AggregationError writeError))
        {
            await FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, writeError, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        AggregateResponseMetrics? emittedMetrics = timing.Enabled
            ? WriteTrailingMetrics(httpContext, services.ResultWriter, aggregator, correlationId, timing, responseStartTicks)
            : null;

        await httpContext.Response.BodyWriter.CompleteAsync().ConfigureAwait(false);

        WsasServiceLogMessages.AggregationCompleted(
            services.Logger,
            correlationId,
            aggregationResult.LinesProcessed,
            aggregationResult.UniqueStations);

        if (emittedMetrics is not null)
        {
            WsasServiceLogMessages.RequestTimingMetrics(
                services.Logger,
                correlationId,
                emittedMetrics.PayloadDeliveryMs,
                emittedMetrics.ResponseHandlingMs,
                emittedMetrics.TotalRequestMs);
        }
    }

    private static AggregateResponseMetrics WriteTrailingMetrics(
        HttpContext httpContext,
        JsonlResultWriter resultWriter,
        IWeatherAggregator aggregator,
        string correlationId,
        RequestTimingContext timing,
        long responseStartTicks)
    {
        long responseWrittenTicks = Stopwatch.GetTimestamp();
        double responseGenerationMs = Stopwatch.GetElapsedTime(responseStartTicks, responseWrittenTicks).TotalMilliseconds;
        double payloadDeliveryMs = Stopwatch.GetElapsedTime(timing.RequestStartTicks, timing.PayloadDeliveredTicks).TotalMilliseconds;
        double responseHandlingMs = Stopwatch.GetElapsedTime(timing.PayloadDeliveredTicks, responseWrittenTicks).TotalMilliseconds;
        double totalRequestMs = Stopwatch.GetElapsedTime(timing.RequestStartTicks, responseWrittenTicks).TotalMilliseconds;

        aggregator.TryGetMetrics(out AggregationMetrics coreMetrics);
        double totalSessionMs = coreMetrics.PayloadWallMs + responseGenerationMs;

        var metrics = new AggregateResponseMetrics(
            correlationId,
            coreMetrics.RecordsProcessed,
            coreMetrics.UniqueStations,
            payloadDeliveryMs,
            coreMetrics.PayloadWallMs,
            coreMetrics.ParseAndAccumulateMs,
            coreMetrics.AvgRecordNs,
            responseGenerationMs,
            totalSessionMs,
            responseHandlingMs,
            totalRequestMs);

        resultWriter.WriteMetricsLine(httpContext.Response.BodyWriter, new AggregateMetricsLine(metrics));
        return metrics;
    }

    private static Task FailWithAggregationErrorAsync(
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
}
