namespace WSAS.Core.Services.Experiments;

internal readonly record struct RawRecordSlices(
    ByteSlice StationNameRaw,
    bool StationNameIsEscaped,
    ByteSlice TemperatureRaw);