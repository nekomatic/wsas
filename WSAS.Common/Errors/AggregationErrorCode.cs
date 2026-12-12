namespace WSAS.Common.Errors;

public enum AggregationErrorCode
{
    Unknown = 0,
    MalformedJson,
    InvalidStationName,
    InvalidTemperature,
    LineTooLong,
    StationCapacityExceeded,
    InvalidState,
    Canceled,
    UnexpectedFailure
}
