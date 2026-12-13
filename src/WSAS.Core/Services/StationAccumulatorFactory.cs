using WSAS.Core.Configuration;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationAccumulatorFactory : IStationAccumulatorFactory
{
    private readonly IStationNameNormalizer _normalizer;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly WsasCoreBufferPools _bufferPools;

    internal StationAccumulatorFactory(
        IStationNameNormalizer normalizer,
        WsasCoreConfigurationSnapshot options,
        WsasCoreBufferPools? bufferPools = null)
    {
        _normalizer = normalizer;
        _options = options;
        _bufferPools = bufferPools ?? WsasCoreBufferPools.Default;
    }

    public IStationAccumulator Create() => new StationAccumulator(_normalizer, _options, _bufferPools);
}
