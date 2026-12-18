namespace WSAS.Core.Services.Experiments;

internal static class PipelineConstants
{
    // Minimum permitted length of a decoded UTF-8 station name in bytes.
    public const int MinStationNameBytes = 1;

    // Maximum permitted length of a decoded UTF-8 station name in bytes.
    public const int MaxStationNameBytes = 100;

    // Worst-case JSON string escape expansion ratio (\u00XX is 6 raw bytes for 1 UTF-8 byte).
    public const int MaxJsonEscapeExpansionFactor = 6;

    // Maximum raw escaped byte length of a JSON stationName token that can still decode
    // to at most MaxStationNameBytes UTF-8 bytes.
    public const int MaxRawEscapedStationNameBytes = MaxStationNameBytes * MaxJsonEscapeExpansionFactor;

    // Maximum UTF-16 char count produced from a valid MaxStationNameBytes UTF-8 station name;
    // used to size stack-allocated normalization buffers.
    public const int MaxStationNameChars = MaxStationNameBytes;

    // Minimum valid fixed-point temperature in tenths of a degree (-99.9 C).
    public const short MinTemperatureTenths = -999;

    // Maximum valid fixed-point temperature in tenths of a degree (99.9 C).
    public const short MaxTemperatureTenths = 999;

    // Fixed-point divisor converting integer tenths back to decimal degrees with 1 fractional digit.
    public const decimal TemperatureDecimalScale = 10m;

    // Default maximum byte length of a single JSONL record (excluding trailing \r\n).
    public const int DefaultMaxLineBytes = 1024;

    // Extra byte reserved alongside MaxLineBytes to accommodate an optional trailing '\r'
    // before line framing strips CR from CRLF line endings.
    public const int CarriageReturnOverheadBytes = 1;

    // Default hard upper bound on distinct stations tracked in memory per pipeline run.
    public const int DefaultMaxUniqueStations = 100_000;

    // Default starting slot/dictionary capacity allocated by ExperimentalStationStore.
    public const int DefaultInitialStationCapacity = 64;

    // Minimum starting capacity enforced when initializing ExperimentalStationStore storage.
    public const int MinInitialStationCapacity = 16;

    // Default upper bound on total measurement records accepted per pipeline run (1 billion).
    public const long DefaultMaxRecords = 1_000_000_000;
}
