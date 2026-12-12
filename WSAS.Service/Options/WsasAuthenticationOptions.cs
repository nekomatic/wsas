namespace WSAS.Service.Options;

internal sealed class WsasAuthenticationOptions
{
    public const string SectionName = "Authentication";
    public const string DefaultHeaderName = "X-Api-Key";
    public const int DefaultMaxHeaderBytes = 256;
    public const int RecommendedMinKeyLength = 32;

    public string ApiKey { get; set; } = string.Empty;

    public string HeaderName { get; set; } = DefaultHeaderName;

    public int MaxHeaderBytes { get; set; } = DefaultMaxHeaderBytes;
}
