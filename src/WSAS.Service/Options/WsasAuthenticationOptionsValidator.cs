using System.Text;
using Microsoft.Extensions.Options;
using WSAS.Service.Logging;

namespace WSAS.Service.Options;

/// <summary>
/// Validates <see cref="WsasAuthenticationOptions"/> at startup so missing or malformed API keys fail fast.
/// </summary>
internal sealed class WsasAuthenticationOptionsValidator(ILogger<WsasAuthenticationOptionsValidator> logger)
    : IValidateOptions<WsasAuthenticationOptions>
{
    private const char MaxPrintableAscii = (char)0x7E;

    public ValidateOptionsResult Validate(string? name, WsasAuthenticationOptions options)
    {
        if (options.MaxHeaderBytes < WsasAuthenticationOptions.MinHeaderBytes ||
            options.MaxHeaderBytes > WsasAuthenticationOptions.MaxHeaderBytesLimit)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasAuthenticationOptions.SectionName}:MaxHeaderBytes must be between " +
                $"{WsasAuthenticationOptions.MinHeaderBytes} and {WsasAuthenticationOptions.MaxHeaderBytesLimit} " +
                $"(actual: {options.MaxHeaderBytes}).");
        }

        if (string.IsNullOrWhiteSpace(options.HeaderName))
        {
            return ValidateOptionsResult.Fail($"{WsasAuthenticationOptions.SectionName}:HeaderName must be non-empty.");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            return ValidateOptionsResult.Fail(
                $"{WsasAuthenticationOptions.SectionName}:ApiKey is required and was not configured. " +
                "Provide it via mounted secret (/run/secrets/Authentication__ApiKey), environment variable (Authentication__ApiKey), or configuration.");
        }

        if (!ContainsOnlyPrintableAscii(options.ApiKey))
        {
            return ValidateOptionsResult.Fail(
                $"{WsasAuthenticationOptions.SectionName}:ApiKey must contain only printable non-whitespace ASCII characters.");
        }

        int keyUtf8Bytes = Encoding.UTF8.GetByteCount(options.ApiKey);
        if (keyUtf8Bytes > options.MaxHeaderBytes)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasAuthenticationOptions.SectionName}:ApiKey length ({keyUtf8Bytes} bytes) exceeds " +
                $"{WsasAuthenticationOptions.SectionName}:MaxHeaderBytes ({options.MaxHeaderBytes}).");
        }

        if (options.ApiKey.Length < WsasAuthenticationOptions.RecommendedMinKeyLength)
        {
            WsasServiceLogMessages.ShortApiKeyConfigured(
                logger,
                options.ApiKey.Length,
                WsasAuthenticationOptions.RecommendedMinKeyLength);
        }

        return ValidateOptionsResult.Success;
    }

    private static bool ContainsOnlyPrintableAscii(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch > MaxPrintableAscii)
            {
                return false;
            }
        }

        return true;
    }
}
