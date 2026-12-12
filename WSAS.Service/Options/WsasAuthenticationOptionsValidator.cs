using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Service.Logging;

namespace WSAS.Service.Options;

internal sealed class WsasAuthenticationOptionsValidator : IValidateOptions<WsasAuthenticationOptions>
{
    private readonly ILogger<WsasAuthenticationOptionsValidator> _logger;

    public WsasAuthenticationOptionsValidator(ILogger<WsasAuthenticationOptionsValidator> logger)
    {
        _logger = logger;
    }

    public ValidateOptionsResult Validate(string? name, WsasAuthenticationOptions options)
    {
        if (options.MaxHeaderBytes is < 16 or > 4096)
        {
            return ValidateOptionsResult.Fail(
                $"Authentication:MaxHeaderBytes must be between 16 and 4096 (actual: {options.MaxHeaderBytes}).");
        }

        if (string.IsNullOrWhiteSpace(options.HeaderName))
        {
            return ValidateOptionsResult.Fail("Authentication:HeaderName must be non-empty.");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            return ValidateOptionsResult.Fail(
                "Authentication:ApiKey is required and was not configured. " +
                "Provide it via configuration or environment variable (e.g. -e Authentication__ApiKey=\"<token>\").");
        }

        foreach (char ch in options.ApiKey)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch > 0x7E)
            {
                return ValidateOptionsResult.Fail(
                    "Authentication:ApiKey must contain only printable non-whitespace ASCII characters.");
            }
        }

        int keyUtf8Bytes = Encoding.UTF8.GetByteCount(options.ApiKey);
        if (keyUtf8Bytes > options.MaxHeaderBytes)
        {
            return ValidateOptionsResult.Fail(
                $"Authentication:ApiKey length ({keyUtf8Bytes} bytes) exceeds Authentication:MaxHeaderBytes ({options.MaxHeaderBytes}).");
        }

        if (options.ApiKey.Length < WsasAuthenticationOptions.RecommendedMinKeyLength)
        {
            WsasServiceLogMessages.ShortApiKeyConfigured(
                _logger,
                options.ApiKey.Length,
                WsasAuthenticationOptions.RecommendedMinKeyLength);
        }

        return ValidateOptionsResult.Success;
    }
}
