using System.Collections.Immutable;

namespace WSAS.Core.Services.Storage;

internal readonly record struct PipelineSummary(
    long LinesProcessed,
    ImmutableArray<StationSummary> Stations,
    long ParseAndAccumulateTicks = 0);
