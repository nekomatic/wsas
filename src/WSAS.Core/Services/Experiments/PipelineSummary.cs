namespace WSAS.Core.Services.Experiments;

internal readonly record struct PipelineSummary(
    long LinesProcessed,
    IReadOnlyList<StationSummary> Stations);