using Microsoft.AspNetCore.Mvc;
using WSAS.Common.Errors;

namespace WSAS.Service.Mapping;

internal static class WsasErrorHttpMapper
{
    public const int ClientClosedRequestStatusCode = 499;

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

    public static ProblemDetails ToProblemDetails(
        in AggregationError error,
        string? instancePath,
        string correlationId)
    {
        (int statusCode, string title) = MapStatus(error.Code);

        // ReSharper disable once UseObjectOrCollectionInitializer
        ProblemDetails problem = new()
        {
            Status = statusCode,
            Title = title,
            Detail = error.Message,
            Instance = instancePath,
        };

        problem.Extensions["errorCode"] = error.Code.ToString();
        problem.Extensions["correlationId"] = correlationId;

        if (error.HasLineNumber)
        {
            problem.Extensions["lineNumber"] = error.LineNumber;
        }

        return problem;
    }
}
