using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Configuration;
using WSAS.Core.Models;
using WSAS.Core.Services;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Tests.Core.TestDoubles;

internal sealed record RecordedLogEntry(
    string CategoryName,
    LogLevel Level,
    EventId EventId,
    string Message,
    Exception? Exception);

internal sealed class RecordingLoggerFactory : ILoggerFactory
{
    private readonly ConcurrentQueue<RecordedLogEntry> _entries = new();

    public IReadOnlyCollection<RecordedLogEntry> Entries => _entries.ToArray();

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public ILogger CreateLogger(string categoryName)
        => new RecordingLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class RecordingLogger : ILogger
    {
        private readonly string _categoryName;
        private readonly ConcurrentQueue<RecordedLogEntry> _entries;

        public RecordingLogger(string categoryName, ConcurrentQueue<RecordedLogEntry> entries)
        {
            _categoryName = categoryName;
            _entries = entries;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _entries.Enqueue(new RecordedLogEntry(
                _categoryName,
                logLevel,
                eventId,
                formatter(state, exception),
                exception));
        }
    }
}

internal sealed class CustomHashNormalizer : IStationNameNormalizer
{
    private readonly Func<byte[], ulong, ulong> _hashSelector;

    public CustomHashNormalizer(Func<byte[], ulong, ulong> hashSelector)
    {
        _hashSelector = hashSelector;
    }

    public Result<AggregationError, Unit> ValidateByteLength(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationName.ValidateByteLength(utf8Name, lineNumber);

    public Result<AggregationError, int> TryFoldToUtf8(ReadOnlySpan<byte> utf8Name, Span<byte> destination, long lineNumber = 0)
        => StationName.TryFoldToUtf8(utf8Name, destination, lineNumber);

    public ulong ComputeHash(ReadOnlySpan<byte> foldedUtf8, ulong seed)
        => _hashSelector(foldedUtf8.ToArray(), seed);

    public Result<AggregationError, string> TryToCamelCase(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationName.TryToCamelCase(utf8Name, lineNumber);
}

internal sealed class TrackingStationAccumulator : IStationAccumulator
{
    private readonly IStationAccumulator _inner;
    private int _disposeCount;

    public TrackingStationAccumulator(IStationAccumulator inner)
    {
        _inner = inner;
    }

    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public int Count => _inner.Count;

    public Result<AggregationError, Unit> TryRecord(ReadOnlySpan<byte> utf8StationName, short temperatureTenths, long lineNumber = 0)
        => _inner.TryRecord(utf8StationName, temperatureTenths, lineNumber);

    public Result<AggregationError, Unit> TryMergeFrom(IStationAccumulator other)
        => _inner.TryMergeFrom(other);

    public Result<AggregationError, StationAggregateEntry[]> BuildSortedResults()
        => _inner.BuildSortedResults();

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        _inner.Dispose();
    }
}

internal sealed class MutableTestCoreConfiguration : IWsasCoreConfiguration
{
    public int InitialCapacity { get; set; } = IWsasCoreConfiguration.DefaultInitialCapacity;

    public int MaxUniqueStations { get; set; } = IWsasCoreConfiguration.DefaultMaxUniqueStations;

    public int MaxLineBytes { get; set; } = IWsasCoreConfiguration.DefaultMaxLineBytes;

    public MidpointRounding RoundingMode { get; set; } = IWsasCoreConfiguration.DefaultRoundingMode;

    public int FlushBatchSize { get; set; } = IWsasCoreConfiguration.DefaultFlushBatchSize;

    public long MaxRecords { get; set; } = IWsasCoreConfiguration.DefaultMaxRecords;
}

internal sealed class TrackingStationAccumulatorFactory : IStationAccumulatorFactory
{
    private readonly IStationAccumulatorFactory _inner;
    private readonly ConcurrentQueue<TrackingStationAccumulator> _created = new();

    public TrackingStationAccumulatorFactory(IStationNameNormalizer normalizer, WsasCoreConfigurationSnapshot options)
    {
        _inner = new StationAccumulatorFactory(normalizer, options);
    }

    public IReadOnlyCollection<TrackingStationAccumulator> Created => _created.ToArray();

    public IStationAccumulator Create()
    {
        var tracked = new TrackingStationAccumulator(_inner.Create());
        _created.Enqueue(tracked);
        return tracked;
    }
}

internal sealed class ThrowingRecordParser : IJsonlRecordParser
{
    public Result<AggregationError, Unit> TryParseLine(
        ReadOnlySpan<byte> utf8Line,
        Span<byte> unescapeScratch,
        long lineNumber,
        out ReadOnlySpan<byte> utf8StationName,
        out short temperatureTenths)
    {
        throw new InvalidOperationException("Simulated unexpected parser failure.");
    }
}

internal sealed class FailingBuildAccumulator : IStationAccumulator
{
    private readonly AggregationError _buildError;

    public FailingBuildAccumulator(AggregationError buildError)
    {
        _buildError = buildError;
    }

    public int DisposeCount { get; private set; }

    public int Count => 0;

    public Result<AggregationError, Unit> TryRecord(ReadOnlySpan<byte> utf8StationName, short temperatureTenths, long lineNumber = 0)
        => Result<AggregationError, Unit>.Ok(Unit.Value);

    public Result<AggregationError, Unit> TryMergeFrom(IStationAccumulator other)
        => Result<AggregationError, Unit>.Ok(Unit.Value);

    public Result<AggregationError, StationAggregateEntry[]> BuildSortedResults()
        => Result<AggregationError, StationAggregateEntry[]>.Err(_buildError);

    public void Dispose() => DisposeCount++;
}

internal sealed class FixedAccumulatorFactory : IStationAccumulatorFactory
{
    private readonly Func<IStationAccumulator> _factory;

    public FixedAccumulatorFactory(Func<IStationAccumulator> factory)
    {
        _factory = factory;
    }

    public IStationAccumulator Create() => _factory();
}
