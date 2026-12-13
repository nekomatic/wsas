using System.Diagnostics.CodeAnalysis;

namespace WSAS.Core.Configuration;

internal static class WsasCoreConfigurationValidator
{
    public static bool TryValidate(
        WsasCoreConfigurationSnapshot configuration,
        [MaybeNullWhen(true)] out string error)
    {
        if (configuration.MaxUniqueStations <= 0)
        {
            error = $"MaxUniqueStations ({configuration.MaxUniqueStations}) must be positive.";
            return false;
        }

        if (configuration.InitialCapacity <= 0 || configuration.InitialCapacity > configuration.MaxUniqueStations)
        {
            error = $"InitialCapacity ({configuration.InitialCapacity}) must be between 1 and MaxUniqueStations ({configuration.MaxUniqueStations}).";
            return false;
        }

        if (configuration.MaxLineBytes < IWsasCoreConfiguration.MinLineBytes)
        {
            error = $"MaxLineBytes ({configuration.MaxLineBytes}) must be at least {IWsasCoreConfiguration.MinLineBytes} bytes.";
            return false;
        }

        if (configuration.RoundingMode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven))
        {
            error = $"RoundingMode ({configuration.RoundingMode}) must be AwayFromZero or ToEven.";
            return false;
        }

        if (configuration.FlushBatchSize < 1)
        {
            error = $"FlushBatchSize ({configuration.FlushBatchSize}) must be at least 1.";
            return false;
        }

        if (configuration.MaxRecords <= 0 || configuration.MaxRecords > IWsasCoreConfiguration.DefaultMaxRecords)
        {
            error = $"MaxRecords ({configuration.MaxRecords}) must be between 1 and {IWsasCoreConfiguration.DefaultMaxRecords}.";
            return false;
        }

        error = null!;
        return true;
    }
}
