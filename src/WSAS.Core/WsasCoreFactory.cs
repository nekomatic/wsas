using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WSAS.Common.Abstractions;
using WSAS.Core.Configuration;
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
    /// <returns>An isolated <see cref="IWeatherAggregatorFactory"/> instance.</returns>
    public static IWeatherAggregatorFactory CreateAggregatorFactory(ILoggerFactory? loggerFactory = null)
        => CreateFromSnapshot(WsasCoreConfigurationSnapshot.Default, loggerFactory);

    /// <summary>
    /// Defensively clones and validates <paramref name="configuration"/> once, then creates an isolated
    /// <see cref="IWeatherAggregatorFactory"/> backed by immutable internal configuration.
    /// </summary>
    /// <param name="configuration">Consumer-provided configuration DTO implementing <see cref="IWsasCoreConfiguration"/>.</param>
    /// <param name="loggerFactory">Optional logger factory; falls back to <see cref="NullLoggerFactory.Instance"/> when null.</param>
    /// <returns>An isolated <see cref="IWeatherAggregatorFactory"/> instance.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configuration"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when the cloned configuration fails validation.</exception>
    public static IWeatherAggregatorFactory CreateAggregatorFactory(
        IWsasCoreConfiguration configuration,
        ILoggerFactory? loggerFactory = null)
    {
        WsasCoreConfigurationSnapshot snapshot = WsasCoreConfigurationSnapshot.CloneFrom(configuration);
        if (!WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error))
        {
            throw new ArgumentException(error, nameof(configuration));
        }

        return CreateFromSnapshot(snapshot, loggerFactory);
    }

    /// <summary>
    /// Clones and validates <paramref name="configuration"/> without constructing a factory,
    /// allowing host startup validators to reuse <c>WSAS.Core</c>'s exact validation rules.
    /// </summary>
    /// <param name="configuration">Consumer-provided configuration DTO implementing <see cref="IWsasCoreConfiguration"/>.</param>
    /// <param name="error">Populated with a diagnostic message when validation fails.</param>
    /// <returns><see langword="true"/> when valid; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configuration"/> is null.</exception>
    public static bool TryValidateConfiguration(
        IWsasCoreConfiguration configuration,
        [MaybeNullWhen(true)] out string error)
    {
        WsasCoreConfigurationSnapshot snapshot = WsasCoreConfigurationSnapshot.CloneFrom(configuration);
        return WsasCoreConfigurationValidator.TryValidate(snapshot, out error);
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

        return new WeatherAggregatorFactory(
            pipeline,
            snapshot,
            loggerFactory ?? NullLoggerFactory.Instance);
    }
}
