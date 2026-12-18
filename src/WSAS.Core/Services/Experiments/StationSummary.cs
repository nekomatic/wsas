namespace WSAS.Core.Services.Experiments;

internal readonly record struct StationSummary(
    string StationName,
    decimal Min,
    decimal Mean,
    decimal Max);