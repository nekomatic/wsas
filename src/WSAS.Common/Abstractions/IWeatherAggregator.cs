using System.IO.Pipelines;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;

namespace WSAS.Common.Abstractions;

/// <summary>
/// Per-request stateful aggregator session that streams a UTF-8 JSONL <see cref="PipeReader"/>
/// in a single pass and returns an immutable <see cref="AggregationResult"/> snapshot.
/// </summary>
public interface IWeatherAggregator : IAsyncDisposable, IDisposable
{
    string CorrelationId { get; }

    /// <summary>
    /// Streams, parses, normalizes, and aggregates all measurements from <paramref name="reader"/>.
    /// Does not complete <paramref name="reader"/>; the caller retains pipe lifetime ownership.
    /// </summary>
    ValueTask<Result<AggregationError, AggregationResult>> ProcessAsync(
        PipeReader reader,
        CancellationToken cancellationToken = default);

    bool TryGetMetrics(out AggregationMetrics metrics)
    {
        metrics = default;
        return false;
    }
}
