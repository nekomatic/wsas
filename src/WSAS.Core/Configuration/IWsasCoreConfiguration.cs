namespace WSAS.Core.Configuration;

/// <summary>
/// Read-only configuration contract consumed by <see cref="WsasCoreFactory"/>.
/// Consumers own configuration binding and pass a DTO implementing this interface;
/// <c>WSAS.Core</c> defensively clones every property once before validation and execution.
/// </summary>
public interface IWsasCoreConfiguration
{
    const int DefaultInitialCapacity = 1_024;
    const int DefaultMaxUniqueStations = 100_000;
    const int DefaultMaxLineBytes = 1_024;
    const MidpointRounding DefaultRoundingMode = MidpointRounding.AwayFromZero;
    internal const int MinLineBytes = 128;
    const long DefaultMaxRecords = 1_000_000_000L;
    const int DefaultMaxActiveSessions = 1_024;

    int InitialCapacity { get; }

    int MaxUniqueStations { get; }

    int MaxLineBytes { get; }

    MidpointRounding RoundingMode { get; }

    long MaxRecords => DefaultMaxRecords;

    int MaxActiveSessions => DefaultMaxActiveSessions;
}
