using System.Buffers;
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
        IWeatherAggregatorFactory aggregatorFactory = httpContext.RequestServices.GetRequiredService<IWeatherAggregatorFactory>();
        ILoggerFactory loggerFactory = httpContext.RequestServices.GetRequiredService<ILoggerFactory>();
        ILogger logger = loggerFactory.CreateLogger(typeof(WeatherAggregationEndpoints).FullName!);
        CancellationToken cancellationToken = httpContext.RequestAborted;
        string correlationId = httpContext.TraceIdentifier;

        await using IWeatherAggregator aggregator = aggregatorFactory.Create(correlationId);

        try
        {
            if (!await IngestStreamAsync(httpContext, aggregator, logger, correlationId, cancellationToken).ConfigureAwait(false))
                return;

            await CompleteAndWriteResultsAsync(httpContext, aggregator, logger, correlationId, cancellationToken).ConfigureAwait(false);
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

        await httpContext.Response.BodyWriter.CompleteAsync().ConfigureAwait(false);

        WsasServiceLogMessages.AggregationCompleted(
            logger,
            correlationId,
            summary.LinesProcessed,
            summary.UniqueStations);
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
