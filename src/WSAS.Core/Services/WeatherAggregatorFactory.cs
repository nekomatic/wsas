using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Core.Options;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class WeatherAggregatorFactory : IWeatherAggregatorFactory
{
    private readonly IJsonlRecordParser _parser;
    private readonly IStationAccumulatorFactory _accumulatorFactory;
    private readonly IJsonlResultWriter _writer;
    private readonly WsasCoreOptions _options;
    private readonly ILogger<WeatherAggregatorSession> _sessionLogger;
    private long _sessionSequence;

    internal WeatherAggregatorFactory(
        IJsonlRecordParser parser,
        IStationAccumulatorFactory accumulatorFactory,
        IJsonlResultWriter writer,
        IOptions<WsasCoreOptions> options,
        ILoggerFactory loggerFactory)
    {
        _parser = parser;
        _accumulatorFactory = accumulatorFactory;
        _writer = writer;
        _options = options.Value;
        // ReSharper disable once ContextualLoggerProblem
        _sessionLogger = loggerFactory.CreateLogger<WeatherAggregatorSession>();
    }

    public IWeatherAggregator Create()
        => CreateCore(NextCorrelationId());

    public IWeatherAggregator Create(string correlationId)
        => CreateCore(string.IsNullOrWhiteSpace(correlationId) ? NextCorrelationId() : correlationId);

    private IWeatherAggregator CreateCore(string effectiveCorrelationId)
    {
        IStationAccumulator accumulator = _accumulatorFactory.Create();
        return new WeatherAggregatorSession(
            effectiveCorrelationId,
            _parser,
            accumulator,
            _writer,
            _options,
            _sessionLogger);
    }

    private string NextCorrelationId()
        => $"wsas-{Interlocked.Increment(ref _sessionSequence)}";
}
