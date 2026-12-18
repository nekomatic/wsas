using WSAS.Core.Configuration;

namespace WSAS.Service.Options;

/// <summary>
/// Host-owned configurable options bound from the "Wsas:Core" section and passed as a read-only
/// <see cref="IWsasCoreConfiguration"/> DTO into <see cref="WSAS.Core.WsasCoreFactory"/>.
/// </summary>
internal sealed class WsasCoreOptions : IWsasCoreConfiguration
{
    public const string SectionName = "Wsas:Core";
    public const int DefaultFlushBatchSize = 256;
    public const int MaxAllowedFlushBatchSize = 1_000_000;

    [ConfigurationKeyName("InitialCapacity")]
    public int InitialCapacity { get; set; } = IWsasCoreConfiguration.DefaultInitialCapacity;

    [ConfigurationKeyName("MaxUniqueStations")]
    public int MaxUniqueStations { get; set; } = IWsasCoreConfiguration.DefaultMaxUniqueStations;

    [ConfigurationKeyName("MaxLineBytes")]
    public int MaxLineBytes { get; set; } = IWsasCoreConfiguration.DefaultMaxLineBytes;

    [ConfigurationKeyName("RoundingMode")]
    public MidpointRounding RoundingMode { get; set; } = IWsasCoreConfiguration.DefaultRoundingMode;

    [ConfigurationKeyName("FlushBatchSize")]
    public int FlushBatchSize { get; set; } = DefaultFlushBatchSize;

    [ConfigurationKeyName("MaxRecords")]
    public long MaxRecords { get; set; } = IWsasCoreConfiguration.DefaultMaxRecords;

    [ConfigurationKeyName("MaxActiveSessions")]
    public int MaxActiveSessions { get; set; } = IWsasCoreConfiguration.DefaultMaxActiveSessions;
}
