namespace WSAS.Client.Configuration;

internal sealed record ClientOptions(
    Uri EndpointUri,
    string ApiKey,
    string ApiKeyHeader,
    long Measurements,
    string? OutputFilePath,
    int ChunkBytes,
    int? Seed,
    TimeSpan Timeout,
    bool Metrics = false,
    bool DisableMeasurementsCountCheck = false)
{
    public const string DefaultApiKeyHeader = "X-Api-Key";
    public const string DefaultAggregatePath = "/api/weather/aggregate";
    public const string DefaultAggregateMetricsPath = "/api/weather/aggregate/metrics";
    public const long MinMeasurements = 1L;
    public const long MaxMeasurements = 1_000_000_000L;
    public const int DefaultChunkBytes = 65_536;
    public const int MinChunkBytes = 512;
    public const int MaxChunkBytes = 4_194_304;
    public const int DefaultTimeoutSeconds = 0;
    public const int MaxTimeoutSeconds = 86_400;
    public const int MaxApiKeyUtf8Bytes = 4_096;
}
