using System.Diagnostics;
using System.IO.Pipelines;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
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

        app.MapPost("/api/weather/aggregate/metrics", HandleAggregateWithMetricsAsync)
            .WithName("AggregateWeatherStationsWithMetrics");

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

    private static Task HandleAggregateAsync(HttpContext httpContext)
        => HandleAggregateCoreAsync(httpContext, includeResponseMetrics: false);

    private static Task HandleAggregateWithMetricsAsync(HttpContext httpContext)
        => HandleAggregateCoreAsync(httpContext, includeResponseMetrics: true);

    private static async Task HandleAggregateCoreAsync(HttpContext httpContext, bool includeResponseMetrics)
    {
        long requestStartTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
        IWeatherAggregatorFactory aggregatorFactory = httpContext.RequestServices.GetRequiredService<IWeatherAggregatorFactory>();
        JsonlResultWriter resultWriter = httpContext.RequestServices.GetRequiredService<JsonlResultWriter>();
        ILoggerFactory loggerFactory = httpContext.RequestServices.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger(typeof(WeatherAggregationEndpoints).FullName!);
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        WsasServiceLogMessages.RequestPayloadStarted(logger, correlationId);

        Result<AggregationError, IWeatherAggregator> createResult =
            aggregatorFactory.Create(correlationId, enableMetrics: includeResponseMetrics);

        if (!createResult.TryGetValue(out IWeatherAggregator? aggregator))
        {
            createResult.TryGetError(out AggregationError createError);
            await FailWithAggregationErrorAsync(httpContext, logger, correlationId, createError, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using (aggregator)
        {
            try
            {
                Result<AggregationError, AggregationResult> processResult = await aggregator
                    .ProcessAsync(httpContext.Request.BodyReader, cancellationToken)
                    .ConfigureAwait(false);

                if (!processResult.TryGetValue(out AggregationResult aggregationResult))
                {
                    processResult.TryGetError(out AggregationError processError);
                    await FailWithAggregationErrorAsync(httpContext, logger, correlationId, processError, cancellationToken).ConfigureAwait(false);
                    return;
                }

                long payloadDeliveredTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
                WsasServiceLogMessages.RequestPayloadDelivered(logger, correlationId);

                await WriteResultsAsync(
                    httpContext,
                    aggregator,
                    resultWriter,
                    aggregationResult,
                    logger,
                    correlationId,
                    includeResponseMetrics,
                    requestStartTicks,
                    payloadDeliveredTicks,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, "Request aborted or canceled.");
                await WriteErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Request was canceled or client disconnected."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (BadHttpRequestException ex)
            {
                WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, ex.Message);
                // ReSharper disable once UseObjectOrCollectionInitializer
                ProblemDetails problem = new()
                {
                    Status = ex.StatusCode,
                    Title = "Bad HTTP Request",
                    Detail = ex.Message,
                    Instance = httpContext.Request.Path.Value,
                };
                problem.Extensions["correlationId"] = correlationId;

                await WriteProblemDetailsAsync(httpContext, ex.StatusCode, problem, CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                WsasServiceLogMessages.ClientStreamAborted(logger, correlationId, ex.Message);
                await WriteErrorAsync(
                    httpContext,
                    new AggregationError(AggregationErrorCode.Canceled, "Client connection terminated prematurely."),
                    correlationId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static async Task WriteResultsAsync(
        HttpContext httpContext,
        IWeatherAggregator aggregator,
        JsonlResultWriter resultWriter,
        AggregationResult aggregationResult,
        ILogger logger,
        string correlationId,
        bool includeResponseMetrics,
        long requestStartTicks,
        long payloadDeliveredTicks,
        CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = JsonlContentType;

        long responseStartTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
        Result<AggregationError, Unit> writeResult = await resultWriter
            .WriteAsync(aggregationResult.Stations, httpContext.Response.BodyWriter, cancellationToken)
            .ConfigureAwait(false);

        if (writeResult.TryGetError(out AggregationError writeError))
        {
            await FailWithAggregationErrorAsync(httpContext, logger, correlationId, writeError, cancellationToken).ConfigureAwait(false);
            return;
        }

        double payloadDeliveryMs = 0.0;
        double responseHandlingMs = 0.0;
        double totalRequestMs = 0.0;

        if (includeResponseMetrics)
        {
            long responseWrittenTicks = Stopwatch.GetTimestamp();
            double responseGenerationMs = Stopwatch.GetElapsedTime(responseStartTicks, responseWrittenTicks).TotalMilliseconds;
            payloadDeliveryMs = Stopwatch.GetElapsedTime(requestStartTicks, payloadDeliveredTicks).TotalMilliseconds;
            responseHandlingMs = Stopwatch.GetElapsedTime(payloadDeliveredTicks, responseWrittenTicks).TotalMilliseconds;
            totalRequestMs = Stopwatch.GetElapsedTime(requestStartTicks, responseWrittenTicks).TotalMilliseconds;

            aggregator.TryGetMetrics(out AggregationMetrics coreMetrics);
            double totalSessionMs = coreMetrics.PayloadWallMs + responseGenerationMs;

            var metricsLine = new AggregateMetricsLine(new AggregateResponseMetrics(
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
                totalRequestMs));

            WriteMetricsJsonLine(httpContext.Response.BodyWriter, metricsLine);
        }

        await httpContext.Response.BodyWriter.CompleteAsync().ConfigureAwait(false);

        WsasServiceLogMessages.AggregationCompleted(
            logger,
            correlationId,
            aggregationResult.LinesProcessed,
            aggregationResult.UniqueStations);

        if (includeResponseMetrics)
        {
            WsasServiceLogMessages.RequestTimingMetrics(
                logger,
                correlationId,
                payloadDeliveryMs,
                responseHandlingMs,
                totalRequestMs);
        }
    }

    private static void WriteMetricsJsonLine(PipeWriter bodyWriter, AggregateMetricsLine metricsLine)
    {
        using (var jsonWriter = new Utf8JsonWriter(bodyWriter))
        {
            JsonSerializer.Serialize(
                jsonWriter,
                metricsLine,
                WsasServiceJsonContext.Default.AggregateMetricsLine);
        }

        Span<byte> newline = bodyWriter.GetSpan(1);
        newline[0] = (byte)'\n';
        bodyWriter.Advance(1);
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

        return WriteErrorAsync(httpContext, error, correlationId, cancellationToken);
    }

    private static Task WriteErrorAsync(
        HttpContext httpContext,
        AggregationError error,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
            return Task.CompletedTask;

        ProblemDetails problem = WsasErrorHttpMapper.ToProblemDetails(
            error,
            httpContext.Request.Path.Value,
            correlationId);

        int statusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        if (statusCode == StatusCodes.Status413PayloadTooLarge)
        {
            httpContext.Response.Headers.Connection = "close";
        }

        return WriteProblemDetailsAsync(httpContext, statusCode, problem, cancellationToken);
    }

    private static async Task WriteProblemDetailsAsync(
        HttpContext httpContext,
        int statusCode,
        ProblemDetails problem,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
            return;

        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = ProblemContentType;

        await JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            problem,
            WsasServiceJsonContext.Default.ProblemDetails,
            cancellationToken).ConfigureAwait(false);
    }
}
