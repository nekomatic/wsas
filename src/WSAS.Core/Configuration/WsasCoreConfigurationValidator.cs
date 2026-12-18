using System.Diagnostics.CodeAnalysis;

namespace WSAS.Core.Configuration;

internal static class WsasCoreConfigurationValidator
{
    internal const int MaxAllowedUniqueStations = 10_000_000;
    internal const int MaxAllowedLineBytes = 1_048_576;
    internal const int MaxAllowedActiveSessions = 1_000_000;

    internal static bool TryValidate(
        WsasCoreConfigurationSnapshot configuration,
        [MaybeNullWhen(true)] out string error)
    {
        if (configuration.MaxUniqueStations <= 0 || configuration.MaxUniqueStations > MaxAllowedUniqueStations)
        {
            error = $"MaxUniqueStations ({configuration.MaxUniqueStations}) must be between 1 and {MaxAllowedUniqueStations}.";
            return false;
        }

        if (configuration.InitialCapacity <= 0 || configuration.InitialCapacity > configuration.MaxUniqueStations)
        {
            error = $"InitialCapacity ({configuration.InitialCapacity}) must be between 1 and MaxUniqueStations ({configuration.MaxUniqueStations}).";
            return false;
        }

        if (configuration.MaxLineBytes < IWsasCoreConfiguration.MinLineBytes || configuration.MaxLineBytes > MaxAllowedLineBytes)
        {
            error = $"MaxLineBytes ({configuration.MaxLineBytes}) must be between {IWsasCoreConfiguration.MinLineBytes} and {MaxAllowedLineBytes} bytes.";
            return false;
        }

        if (configuration.RoundingMode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven))
        {
            error = $"RoundingMode ({configuration.RoundingMode}) must be AwayFromZero or ToEven.";
            return false;
        }

        if (configuration.MaxRecords <= 0 || configuration.MaxRecords > IWsasCoreConfiguration.DefaultMaxRecords)
        {
            error = $"MaxRecords ({configuration.MaxRecords}) must be between 1 and {IWsasCoreConfiguration.DefaultMaxRecords}.";
            return false;
        }

        if (configuration.MaxActiveSessions <= 0 || configuration.MaxActiveSessions > MaxAllowedActiveSessions)
        {
            error = $"MaxActiveSessions ({configuration.MaxActiveSessions}) must be between 1 and {MaxAllowedActiveSessions}.";
            return false;
        }

        error = null!;
        return true;
    }
}
