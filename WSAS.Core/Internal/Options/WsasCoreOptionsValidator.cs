using Microsoft.Extensions.Options;
using WSAS.Core.Options;

namespace WSAS.Core.Internal.Options;

internal sealed class WsasCoreOptionsValidator : IValidateOptions<WsasCoreOptions>
{
    internal WsasCoreOptionsValidator()
    {
    }

    public ValidateOptionsResult Validate(string? name, WsasCoreOptions options)
    {
        if (options.MaxUniqueStations <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"MaxUniqueStations ({options.MaxUniqueStations}) must be positive.");
        }

        if (options.InitialCapacity <= 0 || options.InitialCapacity > options.MaxUniqueStations)
        {
            return ValidateOptionsResult.Fail(
                $"InitialCapacity ({options.InitialCapacity}) must be between 1 and MaxUniqueStations ({options.MaxUniqueStations}).");
        }

        if (options.MaxLineBytes < 128)
        {
            return ValidateOptionsResult.Fail(
                $"MaxLineBytes ({options.MaxLineBytes}) must be at least 128 bytes.");
        }

        if (options.RoundingMode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven))
        {
            return ValidateOptionsResult.Fail(
                $"RoundingMode ({options.RoundingMode}) must be AwayFromZero or ToEven.");
        }

        if (options.FlushBatchSize < 1)
        {
            return ValidateOptionsResult.Fail(
                $"FlushBatchSize ({options.FlushBatchSize}) must be at least 1.");
        }

        return ValidateOptionsResult.Success;
    }
}
