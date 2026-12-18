using System.Diagnostics.CodeAnalysis;

namespace WSAS.Core.Configuration;

/// <summary>
/// Immutable internal snapshot of <see cref="IWsasCoreConfiguration"/> values.
/// Every property is copied once on entry to <c>WSAS.Core</c> so neither post-creation DTO
/// mutations nor repeated getter side effects can alter validated runtime behavior.
/// </summary>
internal sealed class WsasCoreConfigurationSnapshot
{
    internal static WsasCoreConfigurationSnapshot Default { get; } = new();

    internal WsasCoreConfigurationSnapshot(
        int initialCapacity = IWsasCoreConfiguration.DefaultInitialCapacity,
        int maxUniqueStations = IWsasCoreConfiguration.DefaultMaxUniqueStations,
        int maxLineBytes = IWsasCoreConfiguration.DefaultMaxLineBytes,
        MidpointRounding roundingMode = IWsasCoreConfiguration.DefaultRoundingMode,
        long maxRecords = IWsasCoreConfiguration.DefaultMaxRecords,
        int maxActiveSessions = IWsasCoreConfiguration.DefaultMaxActiveSessions)
    {
        InitialCapacity = initialCapacity;
        MaxUniqueStations = maxUniqueStations;
        MaxLineBytes = maxLineBytes;
        RoundingMode = roundingMode;
        MaxRecords = maxRecords;
        MaxActiveSessions = maxActiveSessions;
    }

    internal int InitialCapacity { get; }

    internal int MaxUniqueStations { get; }

    internal int MaxLineBytes { get; }

    internal MidpointRounding RoundingMode { get; }

    internal long MaxRecords { get; }

    internal int MaxActiveSessions { get; }

    internal static bool TryCloneFrom(
        IWsasCoreConfiguration? configuration,
        [NotNullWhen(true)] out WsasCoreConfigurationSnapshot? snapshot,
        [MaybeNullWhen(true)] out string error)
    {
        if (configuration is null)
        {
            snapshot = null;
            error = "Core configuration must not be null.";
            return false;
        }

        try
        {
            snapshot = new WsasCoreConfigurationSnapshot(
                configuration.InitialCapacity,
                configuration.MaxUniqueStations,
                configuration.MaxLineBytes,
                configuration.RoundingMode,
                configuration.MaxRecords,
                configuration.MaxActiveSessions);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            snapshot = null;
            error = $"Failed to read core configuration: {ex.Message}";
            return false;
        }
    }
}
