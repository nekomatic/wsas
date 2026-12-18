namespace WSAS.Core.Services.Experiments.Configuration;

/// <summary>
/// Shared protocol limits and default capacity constants used across the JSONL aggregation pipeline.
/// </summary>
internal static class PipelineConstants
{
    /// <summary>
    /// Minimum permitted length of a decoded UTF-8 station name in bytes.
    /// </summary>
    public const int MinStationNameBytes = 1;

    /// <summary>
    /// Maximum permitted length of a decoded UTF-8 station name in bytes.
    /// </summary>
    public const int MaxStationNameBytes = 100;

    /// <summary>
    /// Maximum UTF-16 char count produced from a valid <see cref="MaxStationNameBytes"/> UTF-8 station name;
    /// used to size stack-allocated normalization buffers.
    /// </summary>
    public const int MaxStationNameChars = MaxStationNameBytes;

    /// <summary>
    /// Default maximum byte length of a single JSONL record (excluding trailing <c>\r\n</c>).
    /// </summary>
    public const int DefaultMaxLineBytes = 1024;

    /// <summary>
    /// Default hard upper bound on distinct stations tracked in memory per pipeline run.
    /// </summary>
    public const int DefaultMaxUniqueStations = 100_000;

    /// <summary>
    /// Default starting dictionary capacity allocated by <c>StationStore</c>.
    /// </summary>
    public const int DefaultInitialStationCapacity = 64;

    /// <summary>
    /// Minimum starting capacity enforced when initializing <c>StationStore</c> storage.
    /// </summary>
    public const int MinInitialStationCapacity = 16;

    /// <summary>
    /// Default upper bound on total measurement records accepted per pipeline run (1 billion).
    /// </summary>
    public const long DefaultMaxRecords = 1_000_000_000;
}
