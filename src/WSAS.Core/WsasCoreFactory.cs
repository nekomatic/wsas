using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Configuration;
using WSAS.Core.Errors;
using WSAS.Core.Logging;
using WSAS.Core.Services;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Pipeline;

namespace WSAS.Core;

/// <summary>
/// Isolated public entry point and Pure DI composition root for constructing <c>WSAS.Core</c>
/// aggregation pipelines exposed solely through <c>WSAS.Common</c> abstractions.
/// </summary>
public static class WsasCoreFactory
{
    /// <summary>
    /// Creates an isolated <see cref="IWeatherAggregatorFactory"/> using default core configuration values.
    /// </summary>
    /// <param name="loggerFactory">Optional logger factory; falls back to <see cref="NullLoggerFactory.Instance"/> when null.</param>
    /// <returns>A <see cref="Result{TErr, TVal}"/> containing the initialized <see cref="IWeatherAggregatorFactory"/>.</returns>
    public static Result<AggregationError, IWeatherAggregatorFactory> CreateAggregatorFactory(
        ILoggerFactory? loggerFactory = null)
        => Result<AggregationError, IWeatherAggregatorFactory>.Ok(
            CreateFromSnapshot(WsasCoreConfigurationSnapshot.Default, loggerFactory));

    /// <summary>
    /// Defensively clones and validates <paramref name="configuration"/> once without throwing, then creates an isolated
    /// <see cref="IWeatherAggregatorFactory"/> backed by immutable internal configuration.
    /// </summary>
    /// <param name="configuration">Consumer-provided configuration DTO implementing <see cref="IWsasCoreConfiguration"/>.</param>
    /// <param name="loggerFactory">Optional logger factory; falls back to <see cref="NullLoggerFactory.Instance"/> when null.</param>
    /// <returns>
    /// A <see cref="Result{TErr, TVal}"/> carrying either the initialized <see cref="IWeatherAggregatorFactory"/>
    /// or an <see cref="AggregationError"/> with <see cref="AggregationErrorCode.InvalidConfiguration"/>.
    /// </returns>
    public static Result<AggregationError, IWeatherAggregatorFactory> CreateAggregatorFactory(
        IWsasCoreConfiguration? configuration,
        ILoggerFactory? loggerFactory = null)
    {
        ILoggerFactory effectiveLoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

        if (!WsasCoreConfigurationSnapshot.TryCloneFrom(configuration, out WsasCoreConfigurationSnapshot? snapshot, out string? cloneError))
        {
            return FailInitialization(effectiveLoggerFactory, cloneError);
        }

        if (!WsasCoreConfigurationValidator.TryValidate(snapshot, out string? validationError))
        {
            return FailInitialization(effectiveLoggerFactory, validationError);
        }

        return Result<AggregationError, IWeatherAggregatorFactory>.Ok(
            CreateFromSnapshot(snapshot, effectiveLoggerFactory));
    }

    /// <summary>
    /// Clones and validates <paramref name="configuration"/> without throwing or constructing a factory,
    /// allowing host startup validators to reuse <c>WSAS.Core</c>'s exact validation rules.
    /// </summary>
    /// <param name="configuration">Consumer-provided configuration DTO implementing <see cref="IWsasCoreConfiguration"/>.</param>
    /// <param name="error">Populated with a diagnostic message when validation fails.</param>
    /// <returns><see langword="true"/> when valid; otherwise <see langword="false"/>.</returns>
    public static bool TryValidateConfiguration(
        IWsasCoreConfiguration? configuration,
        [MaybeNullWhen(true)] out string error)
    {
        if (!WsasCoreConfigurationSnapshot.TryCloneFrom(configuration, out WsasCoreConfigurationSnapshot? snapshot, out error))
        {
            return false;
        }

        return WsasCoreConfigurationValidator.TryValidate(snapshot, out error);
    }

    private static Result<AggregationError, IWeatherAggregatorFactory> FailInitialization(
        ILoggerFactory loggerFactory,
        string diagnosticMessage)
    {
        TryLogCoreInitializationFailed(loggerFactory, diagnosticMessage);
        var coreErr = new CoreSessionError(CoreSessionErrorCode.InvalidConfiguration, diagnosticMessage);
        return Result<AggregationError, IWeatherAggregatorFactory>.Err(CoreErrorMapper.ToPublicError(coreErr));
    }

    private static IWeatherAggregatorFactory CreateFromSnapshot(
        WsasCoreConfigurationSnapshot snapshot,
        ILoggerFactory? loggerFactory)
    {
        var pipelineOptions = new PipelineOptions(
            snapshot.MaxLineBytes,
            snapshot.MaxUniqueStations,
            snapshot.MaxRecords,
            snapshot.InitialCapacity,
            snapshot.RoundingMode,
            SkipWhitespaceOnlyLines: false);

        // Pure DI composition root: allocate stateless parser/pipeline singletons once by hand.
        var recordParser = new JsonlRecordParser();
        var stationNameNormalizer = new StationNameNormalizer();
        var temperatureParser = new TemperatureParser();
        var pipeline = new JsonlPipeline(
            pipelineOptions,
            recordParser,
            stationNameNormalizer,
            temperatureParser);

        ILoggerFactory effectiveLoggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        TryLogCoreFactoryInitialized(effectiveLoggerFactory, snapshot);

        return new WeatherAggregatorFactory(
            pipeline,
            snapshot,
            effectiveLoggerFactory);
    }

    private static void TryLogCoreFactoryInitialized(
        ILoggerFactory loggerFactory,
        WsasCoreConfigurationSnapshot snapshot)
    {
        try
        {
            ILogger logger = loggerFactory.CreateLogger(typeof(WsasCoreFactory).FullName!);
            WsasCoreLogMessages.CoreFactoryInitialized(
                logger,
                snapshot.InitialCapacity,
                snapshot.MaxUniqueStations,
                snapshot.MaxLineBytes,
                snapshot.MaxRecords,
                snapshot.MaxActiveSessions,
                snapshot.RoundingMode);
        }
        catch
        {
            // Swallow external logger failures so untrusted loggers never abort factory initialization.
        }
    }

    private static void TryLogCoreInitializationFailed(
        ILoggerFactory loggerFactory,
        string diagnosticMessage)
    {
        try
        {
            ILogger logger = loggerFactory.CreateLogger(typeof(WsasCoreFactory).FullName!);
            WsasCoreLogMessages.CoreInitializationFailed(logger, diagnosticMessage);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }
}
