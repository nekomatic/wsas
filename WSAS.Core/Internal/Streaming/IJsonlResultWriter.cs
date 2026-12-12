using System.IO.Pipelines;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Models;

namespace WSAS.Core.Internal.Streaming;

internal interface IJsonlResultWriter
{
    ValueTask<Result<AggregationError, Unit>> WriteAsync(
        ReadOnlyMemory<StationAggregateEntry> aggregates,
        PipeWriter output,
        CancellationToken cancellationToken = default);
}
