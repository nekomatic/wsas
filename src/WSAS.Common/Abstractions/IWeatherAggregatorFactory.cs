using WSAS.Common.Errors;
using WSAS.Common.Primitives;

namespace WSAS.Common.Abstractions;

/// <summary>
/// Singleton entry point resolved from DI by host applications to instantiate
/// isolated per-request weather aggregator sessions.
/// </summary>
public interface IWeatherAggregatorFactory
{
    Result<AggregationError, IWeatherAggregator> Create(string correlationId, bool enableMetrics = false);
}
