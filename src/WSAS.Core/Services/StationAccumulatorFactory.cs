using WSAS.Core.Configuration;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationAccumulatorFactory : IStationAccumulatorFactory
{
    private readonly IStationNameNormalizer _normalizer;
    private readonly WsasCoreConfigurationSnapshot _options;

    internal StationAccumulatorFactory(
        IStationNameNormalizer normalizer,
        WsasCoreConfigurationSnapshot options)
    {
        _normalizer = normalizer;
        _options = options;
    }

    public IStationAccumulator Create() => new StationAccumulator(_normalizer, _options);
}
