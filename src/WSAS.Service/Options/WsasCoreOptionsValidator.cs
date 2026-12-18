using Microsoft.Extensions.Options;
using WSAS.Core;

namespace WSAS.Service.Options;

/// <summary>
/// Validates <see cref="WsasCoreOptions"/> at startup using <see cref="WsasCoreFactory.TryValidateConfiguration"/>
/// plus service-owned response flushing limits.
/// </summary>
internal sealed class WsasCoreOptionsValidator : IValidateOptions<WsasCoreOptions>
{
    public ValidateOptionsResult Validate(string? name, WsasCoreOptions options)
    {
        if (!WsasCoreFactory.TryValidateConfiguration(options, out string? error))
        {
            return ValidateOptionsResult.Fail(error);
        }

        if (options.FlushBatchSize < WsasCoreOptions.MinFlushBatchSize ||
            options.FlushBatchSize > WsasCoreOptions.MaxAllowedFlushBatchSize)
        {
            return ValidateOptionsResult.Fail(
                $"FlushBatchSize ({options.FlushBatchSize}) must be between " +
                $"{WsasCoreOptions.MinFlushBatchSize} and {WsasCoreOptions.MaxAllowedFlushBatchSize}.");
        }

        return ValidateOptionsResult.Success;
    }
}
