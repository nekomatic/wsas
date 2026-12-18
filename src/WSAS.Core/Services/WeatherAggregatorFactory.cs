using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Configuration;
using WSAS.Core.Errors;
using WSAS.Core.Logging;
using WSAS.Core.Services.Experiments.Pipeline;

namespace WSAS.Core.Services;

internal sealed class WeatherAggregatorFactory : IWeatherAggregatorFactory
{
    internal const int MaxCorrelationIdLength = 128;
    private const string InvalidCorrelationIdLogPlaceholder = "<invalid>";

    private readonly JsonlPipeline _pipeline;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly ILogger _factoryLogger;
    private readonly ILogger _sessionLogger;
    private readonly Action<string> _releaseCorrelationId;
    private readonly Lock _sessionsLock = new();
    private readonly HashSet<string> _activeCorrelationIds = new(StringComparer.Ordinal);

    internal WeatherAggregatorFactory(
        JsonlPipeline pipeline,
        WsasCoreConfigurationSnapshot options,
        ILoggerFactory loggerFactory)
    {
        _pipeline = pipeline;
        _options = options;
        _factoryLogger = CreateLogger<WeatherAggregatorFactory>(loggerFactory);
        _sessionLogger = CreateLogger<WeatherAggregatorSession>(loggerFactory);
        _releaseCorrelationId = ReleaseCorrelationId;
    }

    internal int ActiveSessionCount
    {
        get
        {
            lock (_sessionsLock)
            {
                return _activeCorrelationIds.Count;
            }
        }
    }

    public Result<AggregationError, IWeatherAggregator> Create(string correlationId, bool enableMetrics = false)
    {
        if (!TryNormalizeCorrelationId(correlationId, out string normalizedId))
        {
            var invalidErr = new CoreSessionError(
                CoreSessionErrorCode.InvalidCorrelationId,
                "Correlation ID must be a non-empty string containing at least one printable non-whitespace character.");
            LogAdmissionRejected(InvalidCorrelationIdLogPlaceholder, invalidErr);
            return Result<AggregationError, IWeatherAggregator>.Err(CoreErrorMapper.ToPublicError(invalidErr));
        }

        if (!TryReserveCorrelationId(normalizedId, out CoreSessionError reservationError))
        {
            LogAdmissionRejected(normalizedId, reservationError);
            return Result<AggregationError, IWeatherAggregator>.Err(CoreErrorMapper.ToPublicError(reservationError));
        }

        try
        {
            IWeatherAggregator session = new WeatherAggregatorSession(
                normalizedId,
                _pipeline,
                _sessionLogger,
                _releaseCorrelationId,
                enableMetrics);
            return Result<AggregationError, IWeatherAggregator>.Ok(session);
        }
        catch (Exception ex)
        {
            ReleaseCorrelationId(normalizedId);
            LogUnexpectedCreationFailure(normalizedId, ex);
            var unexpectedErr = new CoreSessionError(
                CoreSessionErrorCode.UnexpectedException,
                "Unexpected failure while creating aggregation session.");
            return Result<AggregationError, IWeatherAggregator>.Err(CoreErrorMapper.ToPublicError(unexpectedErr));
        }
    }

    private bool TryReserveCorrelationId(string normalizedId, out CoreSessionError error)
    {
        lock (_sessionsLock)
        {
            if (_activeCorrelationIds.Contains(normalizedId))
            {
                error = new CoreSessionError(
                    CoreSessionErrorCode.DuplicateCorrelationId,
                    $"Correlation ID '{normalizedId}' is already in use by an active aggregation session.");
                return false;
            }

            if (_activeCorrelationIds.Count >= _options.MaxActiveSessions)
            {
                error = new CoreSessionError(
                    CoreSessionErrorCode.ActiveSessionLimitExceeded,
                    $"Active session count ({_activeCorrelationIds.Count}) reached configured limit ({_options.MaxActiveSessions}).");
                return false;
            }

            _activeCorrelationIds.Add(normalizedId);
            error = default;
            return true;
        }
    }

    private void ReleaseCorrelationId(string correlationId)
    {
        lock (_sessionsLock)
        {
            _activeCorrelationIds.Remove(correlationId);
        }
    }

    private void LogAdmissionRejected(string safeCorrelationId, in CoreSessionError error)
    {
        try
        {
            WsasCoreLogMessages.SessionAdmissionRejected(_factoryLogger, safeCorrelationId, error.Code, error.Message);
        }
        catch
        {
            // Swallow external logger failures so untrusted loggers never abort admission rejection.
        }
    }

    private void LogUnexpectedCreationFailure(string safeCorrelationId, Exception exception)
    {
        try
        {
            WsasCoreLogMessages.UnexpectedFailure(_factoryLogger, safeCorrelationId, exception);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private static ILogger CreateLogger<TCategory>(ILoggerFactory loggerFactory)
    {
        try
        {
            // ReSharper disable once ContextualLoggerProblem
            return loggerFactory.CreateLogger<TCategory>();
        }
        catch
        {
            return NullLogger.Instance;
        }
    }

    private static bool IsControlChar(char c) => c < 0x20 || c == 0x7F;

    private static bool TryNormalizeCorrelationId(string? correlationId, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            normalized = string.Empty;
            return false;
        }

        int cappedLength = Math.Min(correlationId.Length, MaxCorrelationIdLength);
        bool needsSanitization = correlationId.Length > MaxCorrelationIdLength;
        bool hasPrintableNonWhitespace = false;

        for (int i = 0; i < cappedLength; i++)
        {
            char c = correlationId[i];
            if (IsControlChar(c))
            {
                needsSanitization = true;
            }
            else if (!char.IsWhiteSpace(c))
            {
                hasPrintableNonWhitespace = true;
            }
        }

        if (!hasPrintableNonWhitespace)
        {
            normalized = string.Empty;
            return false;
        }

        if (!needsSanitization)
        {
            normalized = correlationId;
            return true;
        }

        Span<char> buffer = stackalloc char[cappedLength];
        for (int i = 0; i < cappedLength; i++)
        {
            char c = correlationId[i];
            buffer[i] = IsControlChar(c) ? '_' : c;
        }

        normalized = new string(buffer);
        return true;
    }
}
