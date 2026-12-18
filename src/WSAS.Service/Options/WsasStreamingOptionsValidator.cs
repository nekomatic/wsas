using Microsoft.Extensions.Options;

namespace WSAS.Service.Options;

/// <summary>
/// Validates <see cref="WsasStreamingOptions"/> at startup so misconfigured Kestrel limits fail fast.
/// </summary>
internal sealed class WsasStreamingOptionsValidator : IValidateOptions<WsasStreamingOptions>
{
    public ValidateOptionsResult Validate(string? name, WsasStreamingOptions options)
    {
        if (options.MaxRequestBodyBytes <= 0)
        {
            return Fail("MaxRequestBodyBytes", "must be greater than 0", options.MaxRequestBodyBytes);
        }

        if (double.IsNaN(options.MinRequestBodyBytesPerSecond) ||
            double.IsInfinity(options.MinRequestBodyBytesPerSecond) ||
            options.MinRequestBodyBytesPerSecond <= 0)
        {
            return Fail("MinRequestBodyBytesPerSecond", "must be a finite number greater than 0", options.MinRequestBodyBytesPerSecond);
        }

        if (options.MinRequestBodyGracePeriodSeconds < WsasStreamingOptions.MinGracePeriodSeconds)
        {
            return Fail(
                "MinRequestBodyGracePeriodSeconds",
                $"must be at least {WsasStreamingOptions.MinGracePeriodSeconds} seconds",
                options.MinRequestBodyGracePeriodSeconds);
        }

        if (options.RequestHeadersTimeoutSeconds <= 0)
        {
            return Fail("RequestHeadersTimeoutSeconds", "must be greater than 0", options.RequestHeadersTimeoutSeconds);
        }

        if (options.KeepAliveTimeoutSeconds <= 0)
        {
            return Fail("KeepAliveTimeoutSeconds", "must be greater than 0", options.KeepAliveTimeoutSeconds);
        }

        if (options.ShutdownTimeoutSeconds <= 0)
        {
            return Fail("ShutdownTimeoutSeconds", "must be greater than 0", options.ShutdownTimeoutSeconds);
        }

        return ValidateOptionsResult.Success;
    }

    private static ValidateOptionsResult Fail(string key, string expectation, object actual)
        => ValidateOptionsResult.Fail($"{WsasStreamingOptions.SectionName}:{key} {expectation} (actual: {actual}).");
}
