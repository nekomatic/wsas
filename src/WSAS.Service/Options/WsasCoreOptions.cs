using WSAS.Core.Configuration;

namespace WSAS.Service.Options;

/// <summary>
/// Host-owned configurable options bound from the <c>Wsas:Core</c> section and passed as a read-only
/// <see cref="IWsasCoreConfiguration"/> DTO into <see cref="WSAS.Core.WsasCoreFactory"/>.
/// </summary>
internal sealed class WsasCoreOptions : IWsasCoreConfiguration
{
    /// <summary>Configuration section name for core aggregation and response-flushing settings.</summary>
    public const string SectionName = "Wsas:Core";

    /// <summary>Minimum allowed number of JSONL station lines written before flushing the response pipe.</summary>
    public const int MinFlushBatchSize = 1;

    /// <summary>Default number of JSONL station lines buffered before flushing the response pipe.</summary>
    public const int DefaultFlushBatchSize = 256;

    /// <summary>Upper bound on the JSONL response flush batch size.</summary>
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
