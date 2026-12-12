namespace WSAS.Common.Models;

public readonly record struct StationAggregateResult(
    string StationName,
    decimal Min,
    decimal Mean,
    decimal Max);
