namespace WSAS.Service.Options;

/// <summary>
/// Configurable API-key authentication settings bound from the <c>Authentication</c> configuration section.
/// </summary>
internal sealed class WsasAuthenticationOptions
{
    /// <summary>Configuration section name for API-key authentication settings.</summary>
    public const string SectionName = "Authentication";

    /// <summary>Default HTTP header carrying the caller API key.</summary>
    public const string DefaultHeaderName = "X-Api-Key";

    /// <summary>Default maximum allowed UTF-8 byte length of the API key header value.</summary>
    public const int DefaultMaxHeaderBytes = 256;

    /// <summary>Minimum allowed value for <see cref="MaxHeaderBytes"/>.</summary>
    public const int MinHeaderBytes = 16;

    /// <summary>Upper bound for <see cref="MaxHeaderBytes"/> to keep stack-allocated header buffers small (&lt;= 4 KB).</summary>
    public const int MaxHeaderBytesLimit = 4096;

    /// <summary>Minimum recommended API key character length before emitting a startup warning.</summary>
    public const int RecommendedMinKeyLength = 32;

    // Default to string.Empty so startup validation fails fast if ApiKey is not configured.
    [ConfigurationKeyName("ApiKey")]
    public string ApiKey { get; set; } = string.Empty;

    [ConfigurationKeyName("HeaderName")]
    public string HeaderName { get; set; } = DefaultHeaderName;

    [ConfigurationKeyName("MaxHeaderBytes")]
    public int MaxHeaderBytes { get; set; } = DefaultMaxHeaderBytes;
}
