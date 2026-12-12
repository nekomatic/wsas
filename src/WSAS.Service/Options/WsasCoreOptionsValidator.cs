using Microsoft.Extensions.Options;
using WSAS.Core;

namespace WSAS.Service.Options;

/// <summary>
/// Validates <see cref="WsasCoreOptions"/> at startup using <see cref="WsasCoreFactory.TryValidateConfiguration"/>.
/// </summary>
internal sealed class WsasCoreOptionsValidator : IValidateOptions<WsasCoreOptions>
{
    public ValidateOptionsResult Validate(string? name, WsasCoreOptions options)
        => WsasCoreFactory.TryValidateConfiguration(options, out string? error)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(error);
}
