using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;

namespace WSAS.Service.Options;

/// <summary>
/// Trims leading and trailing whitespace (such as secret-file newlines) from bound <see cref="WsasAuthenticationOptions"/> values
/// before startup validation runs.
/// </summary>
[SuppressMessage("ReSharper", "ConditionalAccessQualifierIsNonNullableAccordingToAPIContract")]
internal sealed class WsasAuthenticationOptionsPostConfigure : IPostConfigureOptions<WsasAuthenticationOptions>
{
    public void PostConfigure(string? name, WsasAuthenticationOptions options)
    {
        // Normalize null/blank to string.Empty so startup validation fails fast if ApiKey or HeaderName is missing/empty.
        options.ApiKey = options.ApiKey?.Trim() ?? string.Empty;
        options.HeaderName = options.HeaderName?.Trim() ?? string.Empty;
    }
}
