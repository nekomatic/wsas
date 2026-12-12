namespace WSAS.Core.StressTests.Execution;

internal readonly record struct SessionSummary(
    string SessionId,
    long Items,
    long AverageItemBytes,
    TimeSpan TotalTime,
    double AverageTimePerItemNanoseconds);
