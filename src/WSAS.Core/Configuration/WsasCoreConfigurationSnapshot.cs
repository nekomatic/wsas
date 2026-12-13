namespace WSAS.Core.Configuration;

/// <summary>
/// Immutable internal snapshot of <see cref="IWsasCoreConfiguration"/> values.
/// Every property is copied once on entry to <c>WSAS.Core</c> so neither post-creation DTO
/// mutations nor repeated getter side effects can alter validated runtime behavior.
/// </summary>
internal sealed class WsasCoreConfigurationSnapshot
{
    public static WsasCoreConfigurationSnapshot Default { get; } = new();

    internal WsasCoreConfigurationSnapshot(
        int initialCapacity = IWsasCoreConfiguration.DefaultInitialCapacity,
        int maxUniqueStations = IWsasCoreConfiguration.DefaultMaxUniqueStations,
        int maxLineBytes = IWsasCoreConfiguration.DefaultMaxLineBytes,
        MidpointRounding roundingMode = IWsasCoreConfiguration.DefaultRoundingMode,
        int flushBatchSize = IWsasCoreConfiguration.DefaultFlushBatchSize,
        long maxRecords = IWsasCoreConfiguration.DefaultMaxRecords)
    {
        InitialCapacity = initialCapacity;
        MaxUniqueStations = maxUniqueStations;
        MaxLineBytes = maxLineBytes;
        RoundingMode = roundingMode;
        FlushBatchSize = flushBatchSize;
        MaxRecords = maxRecords;
    }

    public int InitialCapacity { get; }

    public int MaxUniqueStations { get; }

    public int MaxLineBytes { get; }

    public MidpointRounding RoundingMode { get; }

    public int FlushBatchSize { get; }

    public long MaxRecords { get; }

    public static WsasCoreConfigurationSnapshot CloneFrom(IWsasCoreConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return new WsasCoreConfigurationSnapshot(
            configuration.InitialCapacity,
            configuration.MaxUniqueStations,
            configuration.MaxLineBytes,
            configuration.RoundingMode,
            configuration.FlushBatchSize,
            configuration.MaxRecords);
    }
}
