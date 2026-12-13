using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Core.Configuration;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class WeatherAggregatorFactory : IWeatherAggregatorFactory
{
    private readonly IJsonlRecordParser _parser;
    private readonly IStationAccumulatorFactory _accumulatorFactory;
    private readonly IJsonlResultWriter _writer;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly ILogger<WeatherAggregatorSession> _sessionLogger;
    private long _sessionSequence;

    internal WeatherAggregatorFactory(
        IJsonlRecordParser parser,
        IStationAccumulatorFactory accumulatorFactory,
        IJsonlResultWriter writer,
        WsasCoreConfigurationSnapshot options,
        ILoggerFactory loggerFactory)
    {
        _parser = parser;
        _accumulatorFactory = accumulatorFactory;
        _writer = writer;
        _options = options;
        // ReSharper disable once ContextualLoggerProblem
        _sessionLogger = loggerFactory.CreateLogger<WeatherAggregatorSession>();
    }

    public IWeatherAggregator Create()
        => CreateCore(NextCorrelationId(), enableMetrics: false);

    public IWeatherAggregator Create(string correlationId)
        => CreateCore(string.IsNullOrWhiteSpace(correlationId) ? NextCorrelationId() : correlationId, enableMetrics: false);

    public IWeatherAggregator Create(string correlationId, bool enableMetrics)
        => CreateCore(string.IsNullOrWhiteSpace(correlationId) ? NextCorrelationId() : correlationId, enableMetrics);

    private IWeatherAggregator CreateCore(string effectiveCorrelationId, bool enableMetrics)
    {
        IStationAccumulator accumulator = _accumulatorFactory.Create();
        return new WeatherAggregatorSession(
            effectiveCorrelationId,
            _parser,
            accumulator,
            _writer,
            _options,
            _sessionLogger,
            enableMetrics);
    }

    private string NextCorrelationId()
        => $"wsas-{Interlocked.Increment(ref _sessionSequence)}";
}
