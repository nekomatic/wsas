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
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:MaxRequestBodyBytes must be greater than 0 (actual: {options.MaxRequestBodyBytes}).");
        }

        if (double.IsNaN(options.MinRequestBodyBytesPerSecond) ||
            double.IsInfinity(options.MinRequestBodyBytesPerSecond) ||
            options.MinRequestBodyBytesPerSecond <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:MinRequestBodyBytesPerSecond must be a finite number greater than 0 (actual: {options.MinRequestBodyBytesPerSecond}).");
        }

        if (options.MinRequestBodyGracePeriodSeconds < WsasStreamingOptions.MinGracePeriodSeconds)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:MinRequestBodyGracePeriodSeconds must be at least {WsasStreamingOptions.MinGracePeriodSeconds} seconds (actual: {options.MinRequestBodyGracePeriodSeconds}).");
        }

        if (options.RequestHeadersTimeoutSeconds <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:RequestHeadersTimeoutSeconds must be greater than 0 (actual: {options.RequestHeadersTimeoutSeconds}).");
        }

        if (options.KeepAliveTimeoutSeconds <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:KeepAliveTimeoutSeconds must be greater than 0 (actual: {options.KeepAliveTimeoutSeconds}).");
        }

        if (options.ShutdownTimeoutSeconds <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"{WsasStreamingOptions.SectionName}:ShutdownTimeoutSeconds must be greater than 0 (actual: {options.ShutdownTimeoutSeconds}).");
        }

        return ValidateOptionsResult.Success;
    }
}
