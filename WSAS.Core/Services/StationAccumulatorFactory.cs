using Microsoft.Extensions.Options;
using WSAS.Core.Options;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationAccumulatorFactory : IStationAccumulatorFactory
{
    private readonly IStationNameNormalizer _normalizer;
    private readonly WsasCoreOptions _options;

    internal StationAccumulatorFactory(
        IStationNameNormalizer normalizer,
        IOptions<WsasCoreOptions> options)
    {
        _normalizer = normalizer;
        _options = options.Value;
    }

    public IStationAccumulator Create() => new StationAccumulator(_normalizer, _options);
}
