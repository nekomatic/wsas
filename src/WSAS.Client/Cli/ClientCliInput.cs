namespace WSAS.Client.Cli;

internal sealed record ClientCliInput(
    string? ConfigPath = null,
    string? Url = null,
    string? ApiKey = null,
    string? ApiKeyHeader = null,
    string? Measurements = null,
    string? OutputFile = null,
    int? ChunkBytes = null,
    int? Seed = null,
    int? TimeoutSeconds = null,
    bool? Metrics = null,
    bool? DisableMeasurementsCountCheck = null);