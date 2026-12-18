namespace WSAS.Common.Errors;

// Values set in case of any code rearrangements, but do not carry any semantic meaning
public enum AggregationErrorCode
{
    Unknown = 0,
    ParserMalformedJson = 1,
    ParserInvalidStationName = 2,
    ParserInvalidTemperature = 3,
    LineTooLong = 4,
    StationCapacityExceeded = 5,
    InvalidState = 6,
    Canceled = 7,
    UnexpectedFailure = 8,
    RecordLimitExceeded = 9
}

public enum ErrorCode
{
    Unknown = 0,
    UnexpectedFailure = 1
}
