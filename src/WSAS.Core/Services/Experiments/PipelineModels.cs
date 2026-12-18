namespace WSAS.Core.Services.Experiments;

internal enum PipelineErrorCode
{
    None = 0,
    MalformedJson = 1,
    InvalidStationName = 2,
    InvalidTemperature = 3,
    LineTooLong = 4,
    StationLimitExceeded = 5,
    RecordLimitExceeded = 6,
    Canceled = 7,
    StreamReadFailed = 8
}