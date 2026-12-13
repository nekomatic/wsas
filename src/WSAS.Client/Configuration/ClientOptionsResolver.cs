using System.Diagnostics.CodeAnalysis;
using WSAS.Client.Cli;
using WSAS.Client.IO;

namespace WSAS.Client.Configuration;

internal static class ClientOptionsResolver
{
    public static bool TryResolve(
        ClientCliInput cliInput,
        [MaybeNullWhen(false)] out ClientOptions options,
        out IReadOnlyList<string> errors,
        IClientFileSystem? fileSystem = null)
    {
        ClientConfigFileDto? fileConfig = null;
        if (cliInput.ConfigPath is not null)
        {
            if (!ClientConfigLoader.TryLoad(cliInput.ConfigPath, out ClientConfigFileDto? loadedConfig, out string? loadError, fileSystem))
            {
                options = null!;
                errors = [loadError];
                return false;
            }

            fileConfig = loadedConfig;
        }

        string? url = cliInput.Url ?? fileConfig?.Url;
        string? apiKey = cliInput.ApiKey ?? fileConfig?.ApiKey;
        string apiKeyHeader = cliInput.ApiKeyHeader ?? fileConfig?.ApiKeyHeader ?? ClientOptions.DefaultApiKeyHeader;
        string? measurements = cliInput.Measurements ?? fileConfig?.Measurements;
        string? outputFile = cliInput.OutputFile ?? fileConfig?.OutputFile;
        int chunkBytes = cliInput.ChunkBytes ?? fileConfig?.ChunkBytes ?? ClientOptions.DefaultChunkBytes;
        int? seed = cliInput.Seed ?? fileConfig?.Seed;
        int timeoutSeconds = cliInput.TimeoutSeconds ?? fileConfig?.TimeoutSeconds ?? ClientOptions.DefaultTimeoutSeconds;
        bool? metrics = cliInput.Metrics ?? fileConfig?.Metrics;
        bool disableMeasurementsCountCheck = cliInput.DisableMeasurementsCountCheck ?? fileConfig?.DisableMeasurementsCountCheck ?? false;

        return ClientOptionsValidator.TryValidate(
            url,
            apiKey,
            apiKeyHeader,
            measurements,
            outputFile,
            chunkBytes,
            seed,
            timeoutSeconds,
            out options,
            out errors,
            fileSystem,
            metrics,
            disableMeasurementsCountCheck);
    }
}
