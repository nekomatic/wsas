namespace WSAS.Core.Services.Experiments.Storage;

internal readonly record struct StationSummary(
    string StationName,
    decimal Min,
    decimal Mean,
    decimal Max);
