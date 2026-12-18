namespace WSAS.Core.Services.Experiments;

/// <summary>
/// Configuration limits controlling memory bounds and record intake for an experimental JSONL pipeline run.
/// </summary>
/// <param name="MaxLineBytes">
/// Maximum permitted UTF-8 byte length of a single JSONL record (excluding trailing <c>\r\n</c>); lines exceeding this limit fail with <see cref="PipelineErrorCode.LineTooLong"/>.
/// </param>
/// <param name="MaxUniqueStations">
/// Maximum number of distinct case-insensitive stations tracked in memory per run; new stations beyond this limit fail with <see cref="PipelineErrorCode.StationLimitExceeded"/>.
/// </param>
/// <param name="MaxRecords">
/// Maximum total number of non-blank measurement records accepted per run; records beyond this limit fail with <see cref="PipelineErrorCode.RecordLimitExceeded"/>.
/// </param>
internal readonly record struct PipelineOptions(
    int MaxLineBytes,
    int MaxUniqueStations,
    long MaxRecords)
{
    /// <summary>
    /// Initializes a new <see cref="PipelineOptions"/> instance populated with the default limits from <see cref="PipelineConstants"/>.
    /// </summary>
    public PipelineOptions()
        : this(
            PipelineConstants.DefaultMaxLineBytes,
            PipelineConstants.DefaultMaxUniqueStations,
            PipelineConstants.DefaultMaxRecords)
    {
    }

    /// <summary>
    /// Gets an instance initialized with the default pipeline limits from <see cref="PipelineConstants"/>.
    /// </summary>
    public static PipelineOptions Default => new();

    /// <summary>
    /// Returns a copy of these options with any non-positive limit replaced by its corresponding default from <see cref="PipelineConstants"/>.
    /// </summary>
    /// <returns>A valid <see cref="PipelineOptions"/> instance whose limits are all strictly positive.</returns>
    public PipelineOptions Normalize() => new(
        MaxLineBytes > 0 ? MaxLineBytes : PipelineConstants.DefaultMaxLineBytes,
        MaxUniqueStations > 0 ? MaxUniqueStations : PipelineConstants.DefaultMaxUniqueStations,
        MaxRecords > 0 ? MaxRecords : PipelineConstants.DefaultMaxRecords);
}
