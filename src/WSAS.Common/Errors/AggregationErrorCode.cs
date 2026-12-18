namespace WSAS.Common.Errors;

/// <summary>
/// Public client-meaningful error codes exposed across the WSAS boundary.
/// Internal core error diagnostics are mapped and sanitized before leaving WSAS.Core.
/// </summary>
public enum AggregationErrorCode
{
    Unknown = 0,

    // Client input / request validation (HTTP 400)
    MalformedJson = 100,
    InvalidStationName = 101,
    InvalidTemperature = 102,
    InvalidCorrelationId = 103,

    // Admission conflict (HTTP 409)
    DuplicateCorrelationId = 200,

    // Payload & domain limits (HTTP 413 / 422)
    LineTooLong = 300,
    RecordLimitExceeded = 301,
    StationCapacityExceeded = 302,

    // Capacity / backpressure (HTTP 503)
    ActiveSessionLimitExceeded = 400,

    // Cancellation (HTTP 499)
    Canceled = 500,

    // Lifecycle & internal server faults (HTTP 500)
    InvalidState = 600,
    UnexpectedFailure = 601,
    InvalidConfiguration = 602
}
