using Microsoft.AspNetCore.Mvc;
using WSAS.Common.Errors;

namespace WSAS.Service.Mapping;

internal static class WsasErrorHttpMapper
{
    public const int ClientClosedRequestStatusCode = 499;

    public static (int StatusCode, string Title) MapStatus(AggregationErrorCode errorCode) => errorCode switch
    {
        AggregationErrorCode.ParserMalformedJson => (StatusCodes.Status400BadRequest, "Malformed JSONL Record"),
        AggregationErrorCode.ParserInvalidStationName => (StatusCodes.Status400BadRequest, "Invalid Station Name"),
        AggregationErrorCode.ParserInvalidTemperature => (StatusCodes.Status400BadRequest, "Invalid Temperature Value"),
        AggregationErrorCode.LineTooLong => (StatusCodes.Status413PayloadTooLarge, "JSONL Line Too Long"),
        AggregationErrorCode.RecordLimitExceeded => (StatusCodes.Status413PayloadTooLarge, "Record Limit Exceeded"),
        AggregationErrorCode.StationCapacityExceeded => (StatusCodes.Status422UnprocessableEntity, "Unique Station Capacity Exceeded"),
        AggregationErrorCode.Canceled => (ClientClosedRequestStatusCode, "Request Canceled"),
        AggregationErrorCode.InvalidState => (StatusCodes.Status500InternalServerError, "Invalid Aggregator State"),
        AggregationErrorCode.UnexpectedFailure => (StatusCodes.Status500InternalServerError, "Unexpected Aggregation Failure"),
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
