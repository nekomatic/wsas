namespace WSAS.Core.StressTests.Cli;

internal sealed record StressRunOptions(
    string? StationsFile,
    int RawStations,
    int Sessions,
    long Items,
    int Concurrency,
    int ChunkBytes,
    int? Seed,
    bool PrintResults);
