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
    int? TimeoutSeconds = null);

internal sealed record ClientCliParseResult(
    bool ShowHelp,
    bool ShowVersion,
    ClientCliInput Input,
    IReadOnlyList<string> Errors)
{
    public bool IsSuccess => Errors.Count == 0;
}
