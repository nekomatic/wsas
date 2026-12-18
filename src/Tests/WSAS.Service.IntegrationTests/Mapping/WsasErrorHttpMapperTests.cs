using Microsoft.AspNetCore.Http;
using WSAS.Common.Errors;
using WSAS.Service.Mapping;

namespace WSAS.Service.IntegrationTests.Mapping;

[TestClass]
public sealed class WsasErrorHttpMapperTests
{
    [TestMethod(DisplayName = "Maps every AggregationErrorCode to its expected HTTP status code.")]
    [DataRow(AggregationErrorCode.MalformedJson, StatusCodes.Status400BadRequest)]
    [DataRow(AggregationErrorCode.InvalidStationName, StatusCodes.Status400BadRequest)]
    [DataRow(AggregationErrorCode.InvalidTemperature, StatusCodes.Status400BadRequest)]
    [DataRow(AggregationErrorCode.InvalidCorrelationId, StatusCodes.Status400BadRequest)]
    [DataRow(AggregationErrorCode.DuplicateCorrelationId, StatusCodes.Status409Conflict)]
    [DataRow(AggregationErrorCode.LineTooLong, StatusCodes.Status413PayloadTooLarge)]
    [DataRow(AggregationErrorCode.RecordLimitExceeded, StatusCodes.Status413PayloadTooLarge)]
    [DataRow(AggregationErrorCode.StationCapacityExceeded, StatusCodes.Status422UnprocessableEntity)]
    [DataRow(AggregationErrorCode.ActiveSessionLimitExceeded, StatusCodes.Status503ServiceUnavailable)]
    [DataRow(AggregationErrorCode.Canceled, WsasErrorHttpMapper.ClientClosedRequestStatusCode)]
    [DataRow(AggregationErrorCode.InvalidState, StatusCodes.Status500InternalServerError)]
    [DataRow(AggregationErrorCode.UnexpectedFailure, StatusCodes.Status500InternalServerError)]
    [DataRow(AggregationErrorCode.InvalidConfiguration, StatusCodes.Status500InternalServerError)]
    [DataRow(AggregationErrorCode.Unknown, StatusCodes.Status500InternalServerError)]
    public void MapStatus_MapsAllErrorCodes(AggregationErrorCode code, int expectedStatus)
    {
        (int statusCode, string title) = WsasErrorHttpMapper.MapStatus(code);

        Assert.AreEqual(expectedStatus, statusCode);
        Assert.IsFalse(string.IsNullOrWhiteSpace(title));
    }

    [TestMethod(DisplayName = "Includes lineNumber extension in ProblemDetails only when error has a positive line number.")]
    public void ToProblemDetails_ConditionallyIncludesLineNumber()
    {
        var lineError = new AggregationError(AggregationErrorCode.MalformedJson, "Bad JSON.", LineNumber: 42);
        var lineProblem = WsasErrorHttpMapper.ToProblemDetails(lineError, "/api/weather/aggregate", "corr-1");

        Assert.AreEqual(StatusCodes.Status400BadRequest, lineProblem.Status);
        Assert.AreEqual("Bad JSON.", lineProblem.Detail);
        Assert.AreEqual("/api/weather/aggregate", lineProblem.Instance);
        Assert.AreEqual("MalformedJson", lineProblem.Extensions["errorCode"]);
        Assert.AreEqual("corr-1", lineProblem.Extensions["correlationId"]);
        Assert.AreEqual(42L, lineProblem.Extensions["lineNumber"]);

        var sessionError = new AggregationError(AggregationErrorCode.InvalidState, "Bad state.");
        var sessionProblem = WsasErrorHttpMapper.ToProblemDetails(sessionError, "/api/weather/aggregate", "corr-2");

        Assert.AreEqual(StatusCodes.Status500InternalServerError, sessionProblem.Status);
        Assert.IsFalse(sessionProblem.Extensions.ContainsKey("lineNumber"));
    }
}
