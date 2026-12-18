using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace WSAS.Service.Options;

/// <summary>
/// Configurable Kestrel streaming and timeout limits bound from the <c>Wsas:Streaming</c> section.
/// </summary>
internal sealed class WsasStreamingOptions
{
    /// <summary>Configuration section name for Kestrel streaming and timeout limits.</summary>
    public const string SectionName = "Wsas:Streaming";

    /// <summary>Default maximum request body size in bytes (200 GB exceeds worst-case 1B compact JSONL lines ~143 GB).</summary>
    public const long DefaultMaxRequestBodyBytes = 200_000_000_000L;

    /// <summary>Default minimum sustained request body upload rate in bytes per second.</summary>
    public const double DefaultMinRequestBodyBytesPerSecond = 1_024d;

    /// <summary>Default grace period in seconds before enforcing <see cref="MinRequestBodyBytesPerSecond"/>.</summary>
    public const int DefaultMinRequestBodyGracePeriodSeconds = 30;

    /// <summary>Default timeout in seconds for receiving HTTP request headers.</summary>
    public const int DefaultRequestHeadersTimeoutSeconds = 30;

    /// <summary>Default HTTP keep-alive idle timeout in seconds.</summary>
    public const int DefaultKeepAliveTimeoutSeconds = 130;

    /// <summary>Default graceful host shutdown drain timeout in seconds.</summary>
    public const int DefaultShutdownTimeoutSeconds = 120;

    /// <summary>Minimum allowed grace period in seconds for Kestrel's minimum request body data rate.</summary>
    public const int MinGracePeriodSeconds = 2;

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
