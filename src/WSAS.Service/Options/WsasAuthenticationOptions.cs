using Microsoft.Extensions.Configuration;

namespace WSAS.Service.Options;

internal sealed class WsasAuthenticationOptions
{
    public const string SectionName = "Authentication";
    public const string DefaultHeaderName = "X-Api-Key";
    public const int DefaultMaxHeaderBytes = 256;
    public const int RecommendedMinKeyLength = 32;

    // Default to string.Empty so startup validation fails fast if ApiKey is not configured.
    [ConfigurationKeyName("ApiKey")]
    public string ApiKey { get; set; } = string.Empty;

    [ConfigurationKeyName("HeaderName")]
    public string HeaderName { get; set; } = DefaultHeaderName;

    [ConfigurationKeyName("MaxHeaderBytes")]
    public int MaxHeaderBytes { get; set; } = DefaultMaxHeaderBytes;
}
