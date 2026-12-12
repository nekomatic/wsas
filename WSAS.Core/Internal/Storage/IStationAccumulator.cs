using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Models;

namespace WSAS.Core.Internal.Storage;

internal interface IStationAccumulator : IDisposable
{
    int Count { get; }

    Result<AggregationError, Unit> TryRecord(
        ReadOnlySpan<byte> utf8StationName,
        short temperatureTenths,
        long lineNumber = 0);

    Result<AggregationError, Unit> TryMergeFrom(IStationAccumulator other);

    Result<AggregationError, StationAggregateEntry[]> BuildSortedResults();
}
