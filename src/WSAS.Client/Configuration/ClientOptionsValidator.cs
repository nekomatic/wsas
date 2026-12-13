using System.Diagnostics.CodeAnalysis;
using System.Text;
using WSAS.Client.IO;

namespace WSAS.Client.Configuration;

internal static class ClientOptionsValidator
{
    public static bool TryValidate(
        string? rawUrl,
        string? rawApiKey,
        string? rawApiKeyHeader,
        string? rawMeasurements,
        string? rawOutputFile,
        int chunkBytes,
        int? seed,
        int timeoutSeconds,
        [MaybeNullWhen(false)] out ClientOptions options,
        out IReadOnlyList<string> errors,
        IClientFileSystem? fileSystem = null,
        bool? metricsSetting = null,
        bool disableMeasurementsCountCheck = false)
    {
        var errorList = new List<string>();
        IClientFileSystem fs = fileSystem ?? SystemClientFileSystem.Instance;

        Uri? endpointUri = ValidateUrl(rawUrl, metricsSetting, out bool resolvedMetrics, errorList);
        string? apiKey = ValidateApiKey(rawApiKey, errorList);
        string? apiKeyHeader = ValidateApiKeyHeader(rawApiKeyHeader, errorList);
        long measurements = ValidateMeasurements(rawMeasurements, disableMeasurementsCountCheck, errorList);
        string? outputFilePath = ValidateOutputFile(rawOutputFile, fs, errorList);
        ValidateChunkBytes(chunkBytes, errorList);
        TimeSpan timeout = ValidateTimeout(timeoutSeconds, errorList);

        if (errorList.Count > 0 || endpointUri is null || apiKey is null || apiKeyHeader is null)
        {
            options = null!;
            errors = errorList;
            return false;
        }

        options = new ClientOptions(
            endpointUri,
            apiKey,
            apiKeyHeader,
            measurements,
            outputFilePath,
            chunkBytes,
            seed,
            timeout,
            resolvedMetrics,
            disableMeasurementsCountCheck);
        errors = [];
        return true;
    }

    private static Uri? ValidateUrl(
        string? rawUrl,
        bool? metricsSetting,
        out bool resolvedMetrics,
        List<string> errors)
    {
        resolvedMetrics = metricsSetting ?? false;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errors.Add("Service URL is required (--url or JSON 'url').");
            return null;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out Uri? uri) ||
            uri.Scheme != Uri.UriSchemeHttp ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            errors.Add($"Invalid service URL '{rawUrl}'. Expected an absolute http:// URL.");
            return null;
        }

        string trimmedPath = uri.AbsolutePath.TrimEnd('/');
        if (trimmedPath.Length == 0)
        {
            var builder = new UriBuilder(uri)
            {
                Path = resolvedMetrics ? ClientOptions.DefaultAggregateMetricsPath : ClientOptions.DefaultAggregatePath
            };
            return builder.Uri;
        }

        if (string.Equals(trimmedPath, ClientOptions.DefaultAggregatePath, StringComparison.OrdinalIgnoreCase))
        {
            if (resolvedMetrics)
            {
                var builder = new UriBuilder(uri) { Path = ClientOptions.DefaultAggregateMetricsPath };
                return builder.Uri;
            }

            return uri;
        }

        if (string.Equals(trimmedPath, ClientOptions.DefaultAggregateMetricsPath, StringComparison.OrdinalIgnoreCase))
        {
            if (metricsSetting == false)
            {
                resolvedMetrics = false;
                var builder = new UriBuilder(uri) { Path = ClientOptions.DefaultAggregatePath };
                return builder.Uri;
            }

            resolvedMetrics = true;
            return uri;
        }

        return uri;
    }

    private static string? ValidateApiKey(string? rawApiKey, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            errors.Add("API key is required (--api-key / --token or JSON 'apiKey').");
            return null;
        }

        foreach (char c in rawApiKey)
        {
            if (c < 0x20 || c == 0x7F)
            {
                errors.Add("API key must not contain control characters.");
                return null;
            }
        }

        if (Encoding.UTF8.GetByteCount(rawApiKey) > ClientOptions.MaxApiKeyUtf8Bytes)
        {
            errors.Add($"API key exceeds maximum allowed length of {ClientOptions.MaxApiKeyUtf8Bytes} UTF-8 bytes.");
            return null;
        }

        return rawApiKey;
    }

    private static string? ValidateApiKeyHeader(string? rawHeader, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(rawHeader))
        {
            errors.Add("API key header name must not be empty or whitespace.");
            return null;
        }

        string trimmed = rawHeader.Trim();
        foreach (char c in trimmed)
        {
            if (!IsHttpHeaderTokenChar(c))
            {
                errors.Add($"API key header '{trimmed}' contains invalid HTTP header token character '{c}'.");
                return null;
            }
        }

        return trimmed;
    }

    private static long ValidateMeasurements(string? rawMeasurements, bool disableMeasurementsCountCheck, List<string> errors)
    {
        if (rawMeasurements is null)
        {
            errors.Add("Measurement count is required (--measurements / --count or JSON 'measurements').");
            return 0;
        }

        if (!MeasurementCountParser.TryParse(rawMeasurements, out long resolved, out string? parseError))
        {
            errors.Add(parseError);
            return 0;
        }

        if (resolved < 0L)
        {
            errors.Add($"Measurement count {resolved} cannot be negative.");
            return 0;
        }

        if (!disableMeasurementsCountCheck &&
            (resolved < ClientOptions.MinMeasurements || resolved > ClientOptions.MaxMeasurements))
        {
            errors.Add($"Measurement count {resolved} must be between {ClientOptions.MinMeasurements} and {ClientOptions.MaxMeasurements}.");
            return 0;
        }

        return resolved;
    }

    private static string? ValidateOutputFile(string? rawOutputFile, IClientFileSystem fileSystem, List<string> errors)
    {
        if (rawOutputFile is null)
            return null;

        if (string.IsNullOrWhiteSpace(rawOutputFile))
        {
            errors.Add("Output file path must not be empty or whitespace when specified.");
            return null;
        }

        if (rawOutputFile.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            errors.Add($"Output file path '{rawOutputFile}' contains invalid path characters.");
            return null;
        }

        try
        {
            string fullPath = Path.GetFullPath(rawOutputFile);
            string fileName = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                errors.Add($"Output file path '{rawOutputFile}' must include a valid file name.");
                return null;
            }

            if (fileSystem.DirectoryExists(fullPath))
            {
                errors.Add($"Output file path '{rawOutputFile}' points to an existing directory.");
                return null;
            }

            return fullPath;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errors.Add($"Output file path '{rawOutputFile}' is invalid: {ex.Message}");
            return null;
        }
    }

    private static void ValidateChunkBytes(int chunkBytes, List<string> errors)
    {
        if (chunkBytes < ClientOptions.MinChunkBytes || chunkBytes > ClientOptions.MaxChunkBytes)
            errors.Add($"Chunk size {chunkBytes} must be between {ClientOptions.MinChunkBytes} and {ClientOptions.MaxChunkBytes} bytes.");
    }

    private static TimeSpan ValidateTimeout(int timeoutSeconds, List<string> errors)
    {
        if (timeoutSeconds < 0 || timeoutSeconds > ClientOptions.MaxTimeoutSeconds)
        {
            errors.Add($"Timeout {timeoutSeconds}s must be between 0 (infinite) and {ClientOptions.MaxTimeoutSeconds} seconds.");
            return TimeSpan.Zero;
        }

        return timeoutSeconds == 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(timeoutSeconds);
    }

    private static bool IsHttpHeaderTokenChar(char c) =>
        c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z'
            or '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
}
