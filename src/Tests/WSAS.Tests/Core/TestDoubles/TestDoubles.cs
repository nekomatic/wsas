using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core;
using WSAS.Core.Configuration;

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

internal sealed class MutableTestCoreConfiguration : IWsasCoreConfiguration
{
    public int InitialCapacity { get; set; } = IWsasCoreConfiguration.DefaultInitialCapacity;

    public int MaxUniqueStations { get; set; } = IWsasCoreConfiguration.DefaultMaxUniqueStations;

    public int MaxLineBytes { get; set; } = IWsasCoreConfiguration.DefaultMaxLineBytes;

    public MidpointRounding RoundingMode { get; set; } = IWsasCoreConfiguration.DefaultRoundingMode;

    public long MaxRecords { get; set; } = IWsasCoreConfiguration.DefaultMaxRecords;

    public int MaxActiveSessions { get; set; } = IWsasCoreConfiguration.DefaultMaxActiveSessions;
}

internal static class PipeTestHelper
{
    public static PipeReader CreateChunkedReader(string utf8Text, int chunkSize = 64)
        => CreateChunkedReader(Encoding.UTF8.GetBytes(utf8Text), chunkSize);

    public static PipeReader CreateChunkedReader(byte[] payload, int chunkSize = 64)
        => PipeReader.Create(new ChunkedMemoryStream(payload, chunkSize), new StreamPipeReaderOptions(bufferSize: Math.Max(chunkSize, 16)));

    public static PipeReader CreateMultiSegmentReader(params byte[][] segments)
        => PipeReader.Create(new SegmentedMemoryStream(segments), new StreamPipeReaderOptions(bufferSize: 16));

    public static IWeatherAggregatorFactory RequireFactory(ILoggerFactory? loggerFactory = null)
    {
        Result<AggregationError, IWeatherAggregatorFactory> result = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);
        Assert.IsTrue(result.TryGetValue(out IWeatherAggregatorFactory? factory), "Expected CreateAggregatorFactory to succeed.");
        return factory!;
    }

    public static IWeatherAggregatorFactory RequireFactory(
        IWsasCoreConfiguration configuration,
        ILoggerFactory? loggerFactory = null)
    {
        Result<AggregationError, IWeatherAggregatorFactory> result = WsasCoreFactory.CreateAggregatorFactory(configuration, loggerFactory);
        Assert.IsTrue(result.TryGetValue(out IWeatherAggregatorFactory? factory), "Expected CreateAggregatorFactory to succeed.");
        return factory!;
    }

    public static IWeatherAggregator RequireSession(IWeatherAggregatorFactory factory, string correlationId, bool enableMetrics = false)
    {
        Result<AggregationError, IWeatherAggregator> result = factory.Create(correlationId, enableMetrics);
        Assert.IsTrue(result.TryGetValue(out IWeatherAggregator? session), "Expected factory.Create to succeed.");
        return session!;
    }

    private sealed class ChunkedMemoryStream(byte[] data, int maxChunkBytes) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= data.Length)
            {
                return 0;
            }

            int take = Math.Min(Math.Min(count, Math.Max(1, maxChunkBytes)), data.Length - _offset);
            Buffer.BlockCopy(data, _offset, buffer, offset, take);
            _offset += take;
            return take;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SegmentedMemoryStream(byte[][] segments) : Stream
    {
        private int _segmentIndex;
        private int _offsetInSegment;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => segments.Sum(static s => (long)s.Length);
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_segmentIndex < segments.Length && _offsetInSegment >= segments[_segmentIndex].Length)
            {
                _segmentIndex++;
                _offsetInSegment = 0;
            }

            if (_segmentIndex >= segments.Length)
            {
                return 0;
            }

            byte[] current = segments[_segmentIndex];
            int take = Math.Min(count, current.Length - _offsetInSegment);
            Buffer.BlockCopy(current, _offsetInSegment, buffer, offset, take);
            _offsetInSegment += take;
            return take;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

internal sealed class ThrowingPipeReader(Exception exceptionToThrow) : PipeReader
{
    public override void AdvanceTo(SequencePosition consumed) { }
    public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) { }
    public override void CancelPendingRead() { }
    public override void Complete(Exception? exception = null) { }

    public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        => ValueTask.FromException<ReadResult>(exceptionToThrow);

    public override bool TryRead(out ReadResult result)
    {
        result = default;
        return false;
    }
}
