namespace WSAS.Common.Abstractions;

/// <summary>
/// Singleton entry point resolved from DI by host applications to instantiate
/// isolated per-request weather aggregator sessions.
/// </summary>
public interface IWeatherAggregatorFactory
{
    IWeatherAggregator Create();

    IWeatherAggregator Create(string correlationId);

    IWeatherAggregator Create(string correlationId, bool enableMetrics)
        => Create(correlationId);
}
