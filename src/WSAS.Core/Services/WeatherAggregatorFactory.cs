using System.Buffers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WSAS.Common.Abstractions;
using WSAS.Core.Configuration;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class WeatherAggregatorFactory : IWeatherAggregatorFactory
{
    internal const int MaxCorrelationIdLength = 128;

    private readonly IJsonlRecordParser _parser;
    private readonly IStationAccumulatorFactory _accumulatorFactory;
    private readonly IJsonlResultWriter _writer;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly ILogger _sessionLogger;
    private readonly ArrayPool<byte> _lineBufferPool;
    private long _sessionSequence;

    internal WeatherAggregatorFactory(
        IJsonlRecordParser parser,
        IStationAccumulatorFactory accumulatorFactory,
        IJsonlResultWriter writer,
        WsasCoreConfigurationSnapshot options,
        ILoggerFactory loggerFactory,
        ArrayPool<byte>? lineBufferPool = null)
    {
        _parser = parser;
        _accumulatorFactory = accumulatorFactory;
        _writer = writer;
        _options = options;
        _lineBufferPool = lineBufferPool ?? WsasCoreBufferPools.Default.LineBuffers;

        try
        {
            // ReSharper disable once ContextualLoggerProblem
            _sessionLogger = loggerFactory.CreateLogger<WeatherAggregatorSession>();
        }
        catch
        {
            _sessionLogger = NullLogger.Instance;
        }
    }

    public IWeatherAggregator Create()
        => CreateCore(NextCorrelationId(), enableMetrics: false);

    public IWeatherAggregator Create(string correlationId)
        => CreateCore(ResolveCorrelationId(correlationId), enableMetrics: false);

    public IWeatherAggregator Create(string correlationId, bool enableMetrics)
        => CreateCore(ResolveCorrelationId(correlationId), enableMetrics);

    private IWeatherAggregator CreateCore(string effectiveCorrelationId, bool enableMetrics)
    {
        IStationAccumulator accumulator = _accumulatorFactory.Create();
        try
        {
            return new WeatherAggregatorSession(
                effectiveCorrelationId,
                _parser,
                accumulator,
                _writer,
                _options,
                _sessionLogger,
                enableMetrics,
                _lineBufferPool);
        }
        catch
        {
            accumulator.Dispose();
            throw;
        }
    }

    private string ResolveCorrelationId(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            return NextCorrelationId();
        }

        int cappedLength = Math.Min(correlationId.Length, MaxCorrelationIdLength);
        bool needsSanitization = correlationId.Length > MaxCorrelationIdLength;
        if (!needsSanitization)
        {
            for (int i = 0; i < cappedLength; i++)
            {
                char c = correlationId[i];
                if (c < 0x20 || c == 0x7F)
                {
                    needsSanitization = true;
                    break;
                }
            }
        }

        if (!needsSanitization)
        {
            return correlationId;
        }

        Span<char> buffer = stackalloc char[cappedLength];
        bool hasNonWhitespace = false;
        for (int i = 0; i < cappedLength; i++)
        {
            char c = correlationId[i];
            char sanitized = c < 0x20 || c == 0x7F ? '_' : c;
            buffer[i] = sanitized;
            if (!char.IsWhiteSpace(sanitized))
            {
                hasNonWhitespace = true;
            }
        }

        return hasNonWhitespace ? new string(buffer) : NextCorrelationId();
    }

    private string NextCorrelationId()
        => $"wsas-{Interlocked.Increment(ref _sessionSequence)}";
}
