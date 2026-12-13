using System.Buffers;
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
        ILoggerFactory loggerFactory = httpContext.RequestServices.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger(typeof(WeatherAggregationEndpoints).FullName!);
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        WsasServiceLogMessages.RequestPayloadStarted(logger, correlationId);

        await using IWeatherAggregator aggregator = includeResponseMetrics
            ? aggregatorFactory.Create(correlationId, enableMetrics: true)
            : aggregatorFactory.Create(correlationId);

        try
        {
            if (!await IngestStreamAsync(httpContext, aggregator, logger, correlationId, cancellationToken).ConfigureAwait(false))
                return;

            long payloadDeliveredTicks = includeResponseMetrics ? Stopwatch.GetTimestamp() : 0;
            WsasServiceLogMessages.RequestPayloadDelivered(logger, correlationId);

            await CompleteAndWriteResultsAsync(
                httpContext,
                aggregator,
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

    private static async Task<bool> IngestStreamAsync(
        HttpContext httpContext,
        IWeatherAggregator aggregator,
        ILogger logger,
        string correlationId,
        CancellationToken cancellationToken)
    {
        PipeReader reader = httpContext.Request.BodyReader;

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
                return false;
            }

            Result<AggregationError, SequencePosition> pushResult = await aggregator
                .PushAsync(buffer, isCompleted: readResult.IsCompleted, cancellationToken)
                .ConfigureAwait(false);

            if (!pushResult.TryGetValue(out SequencePosition consumedPosition))
            {
                reader.AdvanceTo(buffer.End);
                pushResult.TryGetError(out AggregationError pushError);
                await FailWithAggregationErrorAsync(httpContext, logger, correlationId, pushError, cancellationToken).ConfigureAwait(false);
                return false;
            }

            reader.AdvanceTo(consumedPosition, buffer.End);

            if (readResult.IsCompleted)
                return true;
        }
    }

    private static async Task CompleteAndWriteResultsAsync(
        HttpContext httpContext,
        IWeatherAggregator aggregator,
        ILogger logger,
        string correlationId,
        bool includeResponseMetrics,
        long requestStartTicks,
        long payloadDeliveredTicks,
        CancellationToken cancellationToken)
    {
        Result<AggregationError, AggregationSummary> completeResult = await aggregator
            .CompleteAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!completeResult.TryGetValue(out AggregationSummary summary))
        {
            completeResult.TryGetError(out AggregationError completeError);
            await FailWithAggregationErrorAsync(httpContext, logger, correlationId, completeError, cancellationToken).ConfigureAwait(false);
            return;
        }

        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = JsonlContentType;

        Result<AggregationError, Unit> writeResult = await aggregator
            .WriteResultsAsync(httpContext.Response.BodyWriter, cancellationToken)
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
            payloadDeliveryMs = Stopwatch.GetElapsedTime(requestStartTicks, payloadDeliveredTicks).TotalMilliseconds;
            responseHandlingMs = Stopwatch.GetElapsedTime(payloadDeliveredTicks, responseWrittenTicks).TotalMilliseconds;
            totalRequestMs = Stopwatch.GetElapsedTime(requestStartTicks, responseWrittenTicks).TotalMilliseconds;

            aggregator.TryGetMetrics(out AggregationMetrics coreMetrics);

            var metricsLine = new AggregateMetricsLine(new AggregateResponseMetrics(
                correlationId,
                coreMetrics.RecordsProcessed,
                coreMetrics.UniqueStations,
                payloadDeliveryMs,
                coreMetrics.PayloadWallMs,
                coreMetrics.ParseAndAccumulateMs,
                coreMetrics.AvgRecordNs,
                coreMetrics.ResponseGenerationMs,
                coreMetrics.TotalSessionMs,
                responseHandlingMs,
                totalRequestMs));

            WriteMetricsJsonLine(httpContext.Response.BodyWriter, metricsLine);
        }

        await httpContext.Response.BodyWriter.CompleteAsync().ConfigureAwait(false);

        WsasServiceLogMessages.AggregationCompleted(
            logger,
            correlationId,
            summary.LinesProcessed,
            summary.UniqueStations);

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
