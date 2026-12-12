using Microsoft.Extensions.Configuration;

namespace WSAS.Core.Options;

public sealed class WsasCoreOptions
{
    public const string SectionName = "Wsas:Core";
    private const int DefaultInitialCapacity = 1_024;
    private const int DefaultMaxUniqueStations = 100_000;
    private const int DefaultMaxLineBytes = 1_024;
    private const int DefaultFlushBatchSize = 256;

    [ConfigurationKeyName("InitialCapacity")]
    public int InitialCapacity { get; set; } = DefaultInitialCapacity;

    [ConfigurationKeyName("MaxUniqueStations")]
    public int MaxUniqueStations { get; set; } = DefaultMaxUniqueStations;

    [ConfigurationKeyName("MaxLineBytes")]
    public int MaxLineBytes { get; set; } = DefaultMaxLineBytes;

    [ConfigurationKeyName("RoundingMode")]
    public MidpointRounding RoundingMode { get; set; } = MidpointRounding.AwayFromZero;

    [ConfigurationKeyName("FlushBatchSize")]
    public int FlushBatchSize { get; set; } = DefaultFlushBatchSize;
}
