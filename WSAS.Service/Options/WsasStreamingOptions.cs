using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;

namespace WSAS.Service.Options;

/// <summary>
/// Configurable Kestrel streaming and timeout limits bound from the "Wsas:Streaming" section.
/// </summary>
internal sealed class WsasStreamingOptions
{
    public const string SectionName = "Wsas:Streaming";

    // 200 GB exceeds the worst-case ~143 GB size of 1,000,000,000 compact JSONL lines while bounding total payload size.
    public const long DefaultMaxRequestBodyBytes = 200_000_000_000L;
    public const double DefaultMinRequestBodyBytesPerSecond = 1_024d;
    public const int DefaultMinRequestBodyGracePeriodSeconds = 30;
    public const int DefaultRequestHeadersTimeoutSeconds = 30;
    public const int DefaultKeepAliveTimeoutSeconds = 130;
    public const int DefaultShutdownTimeoutSeconds = 120;
    public const int MinGracePeriodSeconds = 2;

    // Expected max request body bytes ~145 GB + generous headroom, capped at 200 GB in appsettings.json.
    [ConfigurationKeyName("MaxRequestBodyBytes")]
    public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;

    [ConfigurationKeyName("MinRequestBodyBytesPerSecond")]
    public double MinRequestBodyBytesPerSecond { get; set; } = DefaultMinRequestBodyBytesPerSecond;

    [ConfigurationKeyName("MinRequestBodyGracePeriodSeconds")]
    public int MinRequestBodyGracePeriodSeconds { get; set; } = DefaultMinRequestBodyGracePeriodSeconds;

    [ConfigurationKeyName("RequestHeadersTimeoutSeconds")]
    public int RequestHeadersTimeoutSeconds { get; set; } = DefaultRequestHeadersTimeoutSeconds;

    [ConfigurationKeyName("KeepAliveTimeoutSeconds")]
    public int KeepAliveTimeoutSeconds { get; set; } = DefaultKeepAliveTimeoutSeconds;

    [ConfigurationKeyName("ShutdownTimeoutSeconds")]
    public int ShutdownTimeoutSeconds { get; set; } = DefaultShutdownTimeoutSeconds;

    /// <summary>
    /// Applies the configured streaming bounds and timeouts to Kestrel server limits.
    /// </summary>
    internal void ApplyTo(KestrelServerLimits limits)
    {
        limits.MaxRequestBodySize = MaxRequestBodyBytes;
        limits.MinRequestBodyDataRate = new MinDataRate(
            MinRequestBodyBytesPerSecond,
            TimeSpan.FromSeconds(MinRequestBodyGracePeriodSeconds));
        limits.RequestHeadersTimeout = TimeSpan.FromSeconds(RequestHeadersTimeoutSeconds);
        limits.KeepAliveTimeout = TimeSpan.FromSeconds(KeepAliveTimeoutSeconds);
    }
}
