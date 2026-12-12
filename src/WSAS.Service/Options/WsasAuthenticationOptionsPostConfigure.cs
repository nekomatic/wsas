using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;

namespace WSAS.Service.Options;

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
