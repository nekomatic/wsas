using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Core.Services.Experiments.Configuration;

/// <summary>
/// Configuration limits controlling memory bounds, rounding behavior, and record intake for an experimental JSONL pipeline run.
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
/// <param name="InitialStationCapacity">
/// Initial slot and lookup capacity allocated by the station store before resizing.
/// </param>
/// <param name="RoundingMode">
/// Midpoint rounding strategy applied when computing 1-decimal station mean temperatures (<see cref="MidpointRounding.AwayFromZero"/> or <see cref="MidpointRounding.ToEven"/>).
/// </param>
/// <param name="SkipWhitespaceOnlyLines">
/// When <see langword="true"/>, lines containing only ASCII spaces/tabs before EOL are skipped; when <see langword="false"/>, only empty EOL lines (<c>\n</c>/<c>\r\n</c>) are skipped and whitespace-only lines fail with <see cref="PipelineErrorCode.MalformedJson"/>.
/// </param>
internal readonly record struct PipelineOptions(
    int MaxLineBytes,
    int MaxUniqueStations,
    long MaxRecords,
    int InitialStationCapacity = PipelineConstants.DefaultInitialStationCapacity,
    MidpointRounding RoundingMode = MidpointRounding.AwayFromZero,
    bool SkipWhitespaceOnlyLines = true)
{
    /// <summary>
    /// Initializes a new <see cref="PipelineOptions"/> instance populated with the default limits from <see cref="PipelineConstants"/>.
    /// </summary>
    public PipelineOptions()
        : this(
            PipelineConstants.DefaultMaxLineBytes,
            PipelineConstants.DefaultMaxUniqueStations,
            PipelineConstants.DefaultMaxRecords,
            PipelineConstants.DefaultInitialStationCapacity,
            MidpointRounding.AwayFromZero,
            SkipWhitespaceOnlyLines: true)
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
    public PipelineOptions Normalize()
    {
        if (this == default)
        {
            return Default;
        }

        return new PipelineOptions(
            MaxLineBytes > 0 ? MaxLineBytes : PipelineConstants.DefaultMaxLineBytes,
            MaxUniqueStations > 0 ? MaxUniqueStations : PipelineConstants.DefaultMaxUniqueStations,
            MaxRecords > 0 ? MaxRecords : PipelineConstants.DefaultMaxRecords,
            InitialStationCapacity > 0 ? InitialStationCapacity : PipelineConstants.DefaultInitialStationCapacity,
            RoundingMode is MidpointRounding.AwayFromZero or MidpointRounding.ToEven
                ? RoundingMode
                : MidpointRounding.AwayFromZero,
            SkipWhitespaceOnlyLines);
    }
}
