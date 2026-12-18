namespace WSAS.Core.Services.Experiments.Primitives;

internal enum PipelineErrorCode
{
    None = 0,
    MalformedJson = 1,
    InvalidStationName = 2,
    InvalidTemperature = 3,
    LineTooLong = 4,
    RecordLimitExceeded = 5,
    StationLimitExceeded = 6,
    Canceled = 7,
    StreamReadFailed = 8,
    InternalInvariantViolation = 9
}
