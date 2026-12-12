namespace WSAS.Core.Models;

internal readonly record struct StationAggregateEntry(
    string StationName,
    short MinTenths,
    short MeanTenths,
    short MaxTenths);
