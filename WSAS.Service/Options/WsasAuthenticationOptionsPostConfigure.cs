using Microsoft.Extensions.Options;

namespace WSAS.Service.Options;

internal sealed class WsasAuthenticationOptionsPostConfigure : IPostConfigureOptions<WsasAuthenticationOptions>
{
    public void PostConfigure(string? name, WsasAuthenticationOptions options)
    {
        options.ApiKey = options.ApiKey?.Trim() ?? string.Empty;
        options.HeaderName = string.IsNullOrWhiteSpace(options.HeaderName)
            ? WsasAuthenticationOptions.DefaultHeaderName
            : options.HeaderName.Trim();
    }
}
