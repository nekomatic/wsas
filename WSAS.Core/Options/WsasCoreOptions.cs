namespace WSAS.Core.Options;

public sealed class WsasCoreOptions
{
    public const int DefaultInitialCapacity = 1_024;
    public const int DefaultMaxUniqueStations = 100_000;
    public const int DefaultMaxLineBytes = 1_024;
    public const int DefaultFlushBatchSize = 256;

    public int InitialCapacity { get; set; } = DefaultInitialCapacity;

    public int MaxUniqueStations { get; set; } = DefaultMaxUniqueStations;

    public int MaxLineBytes { get; set; } = DefaultMaxLineBytes;

    public MidpointRounding RoundingMode { get; set; } = MidpointRounding.AwayFromZero;

    public int FlushBatchSize { get; set; } = DefaultFlushBatchSize;
}
