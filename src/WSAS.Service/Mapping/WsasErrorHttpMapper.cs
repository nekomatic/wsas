using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using WSAS.Common.Errors;
using WSAS.Service.Configuration;
using WSAS.Service.Serialization;

namespace WSAS.Service.Mapping;

/// <summary>
/// Maps <see cref="AggregationErrorCode"/> values to HTTP status codes and writes
/// AOT-serialized RFC 9457 <see cref="ProblemDetails"/> responses.
/// </summary>
internal static class WsasErrorHttpMapper
{
    /// <summary>Non-standard status code indicating the client closed or canceled the request stream.</summary>
    public const int ClientClosedRequestStatusCode = 499;

    /// <summary>Maps a domain <see cref="AggregationErrorCode"/> to its HTTP status code and problem title.</summary>
    public static (int StatusCode, string Title) MapStatus(AggregationErrorCode errorCode) => errorCode switch
    {
        AggregationErrorCode.MalformedJson => (StatusCodes.Status400BadRequest, "Malformed JSONL Record"),
        AggregationErrorCode.InvalidStationName => (StatusCodes.Status400BadRequest, "Invalid Station Name"),
        AggregationErrorCode.InvalidTemperature => (StatusCodes.Status400BadRequest, "Invalid Temperature Value"),
        AggregationErrorCode.InvalidCorrelationId => (StatusCodes.Status400BadRequest, "Invalid Correlation ID"),
        AggregationErrorCode.DuplicateCorrelationId => (StatusCodes.Status409Conflict, "Duplicate Correlation ID"),
        AggregationErrorCode.LineTooLong => (StatusCodes.Status413PayloadTooLarge, "JSONL Line Too Long"),
        AggregationErrorCode.RecordLimitExceeded => (StatusCodes.Status413PayloadTooLarge, "Record Limit Exceeded"),
        AggregationErrorCode.StationCapacityExceeded => (StatusCodes.Status422UnprocessableEntity, "Unique Station Capacity Exceeded"),
        AggregationErrorCode.ActiveSessionLimitExceeded => (StatusCodes.Status503ServiceUnavailable, "Active Session Limit Exceeded"),
        AggregationErrorCode.Canceled => (ClientClosedRequestStatusCode, "Request Canceled"),
        AggregationErrorCode.InvalidState => (StatusCodes.Status500InternalServerError, "Invalid Aggregator State"),
        AggregationErrorCode.UnexpectedFailure => (StatusCodes.Status500InternalServerError, "Unexpected Aggregation Failure"),
        AggregationErrorCode.InvalidConfiguration => (StatusCodes.Status500InternalServerError, "Invalid Core Configuration"),
        _ => (StatusCodes.Status500InternalServerError, "Internal Aggregation Error")
    };

    /// <summary>Creates a correlated <see cref="ProblemDetails"/> payload for a generic HTTP failure.</summary>
    public static ProblemDetails CreateProblemDetails(
        int statusCode,
        string title,
        string detail,
        string? instancePath,
        string correlationId)
    {
        return new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = instancePath,
            Extensions =
            {
                [WsasServiceConstants.CorrelationIdExtensionKey] = correlationId
            }
        };
    }

    /// <summary>Converts an <see cref="AggregationError"/> into a correlated RFC 9457 <see cref="ProblemDetails"/> payload.</summary>
    public static ProblemDetails ToProblemDetails(
        in AggregationError error,
        string? instancePath,
        string correlationId)
    {
        (int statusCode, string title) = MapStatus(error.Code);
        ProblemDetails problem = CreateProblemDetails(statusCode, title, error.Message, instancePath, correlationId);
        problem.Extensions[WsasServiceConstants.ErrorCodeExtensionKey] = error.Code.ToString();

        if (error.HasLineNumber)
        {
            problem.Extensions[WsasServiceConstants.LineNumberExtensionKey] = error.LineNumber;
        }

        return problem;
    }

    /// <summary>Writes an <see cref="AggregationError"/> as an RFC 9457 JSON response when the response has not started.</summary>
    public static Task WriteAggregationErrorAsync(
        HttpContext httpContext,
        in AggregationError error,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        ProblemDetails problem = ToProblemDetails(error, httpContext.Request.Path.Value, correlationId);
        int statusCode = problem.Status ?? StatusCodes.Status500InternalServerError;

        // Close the connection on 413 so clients streaming multi-GB payloads stop transmitting immediately.
        if (statusCode == StatusCodes.Status413PayloadTooLarge)
        {
            httpContext.Response.Headers.Connection = WsasServiceConstants.ConnectionClose;
        }

        return WriteProblemDetailsAsync(httpContext, statusCode, problem, cancellationToken);
    }

    /// <summary>Serializes a <see cref="ProblemDetails"/> response using the AOT source-generated JSON context.</summary>
    public static Task WriteProblemDetailsAsync(
        HttpContext httpContext,
        int statusCode,
        ProblemDetails problem,
        CancellationToken cancellationToken)
    {
        if (httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        httpContext.Response.StatusCode = statusCode;
        httpContext.Response.ContentType = WsasServiceConstants.ProblemContentType;

        return JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            problem,
            WsasServiceJsonContext.Default.ProblemDetails,
            cancellationToken);
    }
}
