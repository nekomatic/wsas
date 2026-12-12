using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Options;
using WSAS.Core.Internal.Parsing;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Internal.Streaming;
using WSAS.Core.Options;

namespace WSAS.Core.DependencyInjection;

public static class WsasCoreServiceCollectionExtensions
{
    public static IServiceCollection AddWsasCore(this IServiceCollection services)
        => AddWsasCore(services, static _ => { });

    public static IServiceCollection AddWsasCore(
        this IServiceCollection services,
        Action<WsasCoreOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddOptions<WsasCoreOptions>().ValidateOnStart();
        services.Configure(configure);

        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<WsasCoreOptions>>(new WsasCoreOptionsValidator()));

        services.TryAddSingleton<IStationNameNormalizer>(static _ => new StationNameNormalizer());

        services.TryAddSingleton<IJsonlRecordParser>(static _ => new JsonlRecordParser());

        services.TryAddSingleton<IJsonlResultWriter>(static sp => new JsonlResultWriter(
            sp.GetRequiredService<IOptions<WsasCoreOptions>>()));

        services.TryAddSingleton<IStationAccumulatorFactory>(static sp => new StationAccumulatorFactory(
            sp.GetRequiredService<IStationNameNormalizer>(),
            sp.GetRequiredService<IOptions<WsasCoreOptions>>()));

        services.TryAddSingleton<IWeatherAggregatorFactory>(static sp => new WeatherAggregatorFactory(
            sp.GetRequiredService<IJsonlRecordParser>(),
            sp.GetRequiredService<IStationAccumulatorFactory>(),
            sp.GetRequiredService<IJsonlResultWriter>(),
            sp.GetRequiredService<IOptions<WsasCoreOptions>>(),
            sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance));

        return services;
    }
}
