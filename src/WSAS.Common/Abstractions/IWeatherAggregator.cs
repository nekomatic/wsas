using System.Buffers;
using System.IO.Pipelines;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;

namespace WSAS.Common.Abstractions;

/// <summary>
/// Per-request stateful aggregator session. Owns the underlying internal accumulator,
/// exposes a web-service-agnostic CorrelationId, and supports zero-copy chunk pushing,
/// async backpressure, non-throwing Result returns, and deterministic cleanup.
/// </summary>
public interface IWeatherAggregator : IAsyncDisposable, IDisposable
{
    string CorrelationId { get; }

    ValueTask<Result<AggregationError, SequencePosition>> PushAsync(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted = false,
        CancellationToken cancellationToken = default);

    ValueTask<Result<AggregationError, AggregationSummary>> CompleteAsync(
        CancellationToken cancellationToken = default);

    ValueTask<Result<AggregationError, Unit>> WriteResultsAsync(
        PipeWriter destination,
        CancellationToken cancellationToken = default);

    Result<AggregationError, IAsyncEnumerable<StationAggregateResult>> TryReadResults(
        CancellationToken cancellationToken = default);

    bool TryGetMetrics(out AggregationMetrics metrics)
    {
        metrics = default;
        return false;
    }
}
