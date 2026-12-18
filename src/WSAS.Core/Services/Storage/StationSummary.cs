namespace WSAS.Core.Services.Storage;

internal readonly record struct StationSummary(
    string StationName,
    decimal Min,
    decimal Mean,
    decimal Max);
