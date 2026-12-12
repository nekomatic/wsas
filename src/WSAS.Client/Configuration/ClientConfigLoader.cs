using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using WSAS.Client.IO;

namespace WSAS.Client.Configuration;

internal static class ClientConfigLoader
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static bool TryLoad(
        string configPath,
        [MaybeNullWhen(false)] out ClientConfigFileDto dto,
        [MaybeNullWhen(true)] out string error,
        IClientFileSystem? fileSystem = null)
    {
        dto = null!;

        if (string.IsNullOrWhiteSpace(configPath))
        {
            error = "Option '--config' requires a non-empty file path.";
            return false;
        }

        IClientFileSystem fs = fileSystem ?? SystemClientFileSystem.Instance;
        byte[] utf8Bytes;
        try
        {
            utf8Bytes = fs.ReadAllBytes(configPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            error = $"Configuration file not found: '{configPath}'.";
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            error = $"Failed to read configuration file '{configPath}': {ex.Message}";
            return false;
        }

        ReadOnlySpan<byte> jsonSpan = TrimUtf8Bom(utf8Bytes);
        if (!HasObjectRootToken(jsonSpan, configPath, out error))
            return false;

        try
        {
            ClientConfigFileDto? deserialized = JsonSerializer.Deserialize(jsonSpan, ClientConfigJsonContext.Default.ClientConfigFileDto);
            if (deserialized is null)
            {
                error = $"Configuration file '{configPath}' deserialized to null.";
                return false;
            }

            dto = deserialized;
            error = null!;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON configuration in '{configPath}' (line {ex.LineNumber}, byte {ex.BytePositionInLine}): {ex.Message}";
            return false;
        }
    }

    private static ReadOnlySpan<byte> TrimUtf8Bom(ReadOnlySpan<byte> utf8Bytes) =>
        utf8Bytes.Length >= 3 && utf8Bytes[0] == 0xEF && utf8Bytes[1] == 0xBB && utf8Bytes[2] == 0xBF
            ? utf8Bytes[3..]
            : utf8Bytes;

    private static bool HasObjectRootToken(
        ReadOnlySpan<byte> jsonSpan,
        string configPath,
        [MaybeNullWhen(true)] out string error)
    {
        try
        {
            var reader = new Utf8JsonReader(jsonSpan, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                error = $"Configuration file '{configPath}' root value must be a JSON object.";
                return false;
            }

            error = null!;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON syntax in '{configPath}' (line {ex.LineNumber}, byte {ex.BytePositionInLine}): {ex.Message}";
            return false;
        }
    }
}
