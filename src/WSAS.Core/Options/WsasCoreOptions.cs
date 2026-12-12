using Microsoft.Extensions.Configuration;

namespace WSAS.Core.Options;

public sealed class WsasCoreOptions
{
    public const string SectionName = "Wsas:Core";
    public const int DefaultInitialCapacity = 1_024;
    public const int DefaultMaxUniqueStations = 100_000;
    public const int DefaultMaxLineBytes = 1_024;
    public const int DefaultFlushBatchSize = 256;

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
