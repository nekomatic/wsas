namespace WSAS.Core.Internal.Models;

internal readonly record struct StationAggregateEntry(
    string StationName,
    short MinTenths,
    short MeanTenths,
    short MaxTenths);
