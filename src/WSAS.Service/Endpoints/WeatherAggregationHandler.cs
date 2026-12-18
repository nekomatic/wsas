using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Service.Configuration;
using WSAS.Service.Logging;
using WSAS.Service.Serialization;

namespace WSAS.Service.Endpoints;

/// <summary>
/// Singleton dependencies resolved once at endpoint registration time and shared across aggregation requests.
/// </summary>
internal sealed record WeatherAggregationServices(
    IWeatherAggregatorFactory AggregatorFactory,
    JsonlResultWriter ResultWriter,
    ILogger Logger);

/// <summary>
/// Orchestrates streaming JSONL ingestion, core aggregation, and JSONL response emission for aggregation endpoints.
/// </summary>
internal static class WeatherAggregationHandler
{
    /// <summary>
    /// Executes a single streaming aggregation request from session acquisition through response completion.
    /// </summary>
    public static async Task HandleAsync(
        HttpContext httpContext,
        WeatherAggregationServices services,
        bool includeResponseMetrics)
    {
        RequestTimingTracker timing = RequestTimingTracker.Start(includeResponseMetrics);
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        WsasServiceLogMessages.RequestPayloadStarted(services.Logger, correlationId);

        // 1. Acquire a correlated aggregation session from the isolated core factory.
        Result<AggregationError, IWeatherAggregator> createResult =
            services.AggregatorFactory.Create(correlationId, enableMetrics: includeResponseMetrics);

        if (!createResult.TryGetValue(out IWeatherAggregator? aggregator))
        {
            createResult.TryGetError(out AggregationError createError);
            await WeatherAggregationErrorHandler
                .FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, createError, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        // Dispose the session on every exit path so the correlation ID slot is always released back to the factory.
        await using IWeatherAggregator _ = aggregator;

        try
        {
            // 2. Stream and aggregate the incoming JSONL payload directly from Kestrel's PipeReader.
            Result<AggregationError, AggregationResult> processResult = await aggregator
                .ProcessAsync(httpContext.Request.BodyReader, cancellationToken)
                .ConfigureAwait(false);

            if (!processResult.TryGetValue(out AggregationResult aggregationResult))
            {
                processResult.TryGetError(out AggregationError processError);
                await WeatherAggregationErrorHandler
                    .FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, processError, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            timing = timing.WithPayloadDelivered();
            WsasServiceLogMessages.RequestPayloadDelivered(services.Logger, correlationId);

            // 3. Stream sorted JSONL station aggregates (plus optional trailing metrics) to the response PipeWriter.
            await WriteResultsAsync(httpContext, services, aggregator, aggregationResult, timing, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            await WeatherAggregationErrorHandler
                .HandleStreamAbortAsync(httpContext, services.Logger, correlationId, ex)
                .ConfigureAwait(false);
        }
    }

    private static async Task WriteResultsAsync(
        HttpContext httpContext,
        WeatherAggregationServices services,
        IWeatherAggregator aggregator,
        AggregationResult aggregationResult,
        RequestTimingTracker timing,
        CancellationToken cancellationToken)
    {
        string correlationId = httpContext.TraceIdentifier;
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = WsasServiceConstants.JsonlContentType;

        timing = timing.WithResponseStart();
        Result<AggregationError, Unit> writeResult = await services.ResultWriter
            .WriteAsync(aggregationResult.Stations, httpContext.Response.BodyWriter, cancellationToken)
            .ConfigureAwait(false);

        if (writeResult.TryGetError(out AggregationError writeError))
        {
            await WeatherAggregationErrorHandler
                .FailWithAggregationErrorAsync(httpContext, services.Logger, correlationId, writeError, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        AggregateResponseMetrics? emittedMetrics = null;
        if (timing.Enabled)
        {
            aggregator.TryGetMetrics(out AggregationMetrics coreMetrics);
            emittedMetrics = timing.BuildMetrics(correlationId, coreMetrics);
            services.ResultWriter.WriteMetricsLine(httpContext.Response.BodyWriter, new AggregateMetricsLine(emittedMetrics));
        }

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
}
