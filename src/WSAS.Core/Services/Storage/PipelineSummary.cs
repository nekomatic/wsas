using System.Collections.Immutable;
using WSAS.Common.Models;

namespace WSAS.Core.Services.Storage;

internal readonly record struct PipelineSummary(
    long LinesProcessed,
    ImmutableArray<StationAggregateResult> Stations,
    long ParseAndAccumulateTicks = 0);
