using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Configuration;
using WSAS.Core.Models;
using WSAS.Core.Services.Abstractions;
using WsasCoreLogMessages = WSAS.Core.Logging.WsasCoreLogMessages;

namespace WSAS.Core.Services;

internal sealed class WeatherAggregatorSession : IWeatherAggregator
{
    private enum SessionState
    {
        AcceptingInput,
        Completed,
        Faulted,
        Disposed
    }

    private const int OpIdle = 0;
    private const int OpActive = 1;
    private const int OpDisposePending = 2;
    private const int OpDisposed = 3;

    private readonly IJsonlRecordParser _parser;
    private readonly IJsonlResultWriter _writer;
    private readonly WsasCoreConfigurationSnapshot _options;
    private readonly ILogger _logger;
    private readonly ArrayPool<byte> _lineBufferPool;
    private readonly bool _metricsEnabled;
    private readonly long _sessionCreatedTimestamp;

    private IStationAccumulator? _accumulator;
    private StationAggregateEntry[]? _sortedResults;
    private int _state;
    private int _opState;
    private long _physicalLineNumber;
    private long _recordsProcessed;
    private long _parseAndAccumulateTicks;
    private long _payloadDeliveredTimestamp;
    private AggregationMetrics _metrics;
    private bool _hasMetrics;
    private bool _inputCompleted;
    private bool _hasUnconsumedTail;

    internal WeatherAggregatorSession(
        string correlationId,
        IJsonlRecordParser parser,
        IStationAccumulator accumulator,
        IJsonlResultWriter writer,
        WsasCoreConfigurationSnapshot options,
        ILogger logger,
        bool enableMetrics = false,
        ArrayPool<byte>? lineBufferPool = null)
    {
        CorrelationId = correlationId;
        _parser = parser;
        _accumulator = accumulator;
        _writer = writer;
        _options = options;
        _logger = logger;
        _lineBufferPool = lineBufferPool ?? WsasCoreBufferPools.Default.LineBuffers;
        _metricsEnabled = enableMetrics;
        _state = (int)SessionState.AcceptingInput;
        _opState = OpIdle;

        if (_metricsEnabled)
        {
            _sessionCreatedTimestamp = Stopwatch.GetTimestamp();
        }

        TryLogSessionCreated();
    }

    public string CorrelationId { get; }

    public ValueTask<Result<AggregationError, SequencePosition>> PushAsync(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted = false,
        CancellationToken cancellationToken = default)
    {
        if (!TryEnterOperation(out AggregationError opError))
        {
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(opError));
        }

        try
        {
            var currentState = (SessionState)Volatile.Read(ref _state);
            if (currentState != SessionState.AcceptingInput)
            {
                return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    $"Cannot push input while session is in state '{currentState}'.",
                    _physicalLineNumber)));
            }

            if (_inputCompleted)
            {
                return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    "Cannot push additional chunks after final stream chunk was already processed.",
                    _physicalLineNumber)));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                var cancelErr = new AggregationError(
                    AggregationErrorCode.Canceled,
                    "Input push was canceled.",
                    _physicalLineNumber);
                FaultAndDispose(cancelErr);
                return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(cancelErr));
            }

            long chunkStart = _metricsEnabled ? Stopwatch.GetTimestamp() : 0;
            Span<byte> unescapeScratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
            var consumer = new SessionLineConsumer(_parser, _accumulator!);

            if (!JsonlFraming.ProcessChunk(
                    utf8Chunk,
                    isCompleted,
                    _options.MaxLineBytes,
                    _options.MaxRecords,
                    _lineBufferPool,
                    unescapeScratch,
                    ref _physicalLineNumber,
                    ref _recordsProcessed,
                    ref _hasUnconsumedTail,
                    out SequencePosition consumed,
                    ref consumer,
                    out AggregationError error))
            {
                FaultAndDispose(error);
                return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(error));
            }

            if (_metricsEnabled)
            {
                long chunkEnd = Stopwatch.GetTimestamp();
                _parseAndAccumulateTicks += chunkEnd - chunkStart;
                if (isCompleted)
                {
                    _payloadDeliveredTimestamp = chunkEnd;
                }
            }

            if (isCompleted)
            {
                _inputCompleted = true;
            }

            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Ok(consumed));
        }
        catch (Exception ex)
        {
            TryLogUnexpectedFailure(ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while processing input chunk.",
                _physicalLineNumber);
            FaultAndDispose(unexpectedErr);
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(unexpectedErr));
        }
        finally
        {
            ExitOperation();
        }
    }

    public ValueTask<Result<AggregationError, AggregationSummary>> CompleteAsync(
        CancellationToken cancellationToken = default)
    {
        if (!TryEnterOperation(out AggregationError opError))
        {
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(opError));
        }

        try
        {
            var currentState = (SessionState)Volatile.Read(ref _state);
            if (currentState != SessionState.AcceptingInput)
            {
                return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    $"Cannot complete session in state '{currentState}'.",
                    _physicalLineNumber)));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                var cancelErr = new AggregationError(
                    AggregationErrorCode.Canceled,
                    "Aggregation completion was canceled.",
                    _physicalLineNumber);
                FaultAndDispose(cancelErr);
                return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(cancelErr));
            }

            if (_hasUnconsumedTail)
            {
                var tailErr = new AggregationError(
                    AggregationErrorCode.InvalidState,
                    "Unconsumed partial line remains; pass isCompleted: true on the final PushAsync call before completing.",
                    _physicalLineNumber + 1);
                FaultAndDispose(tailErr);
                return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(tailErr));
            }

            long completeStart = _metricsEnabled ? Stopwatch.GetTimestamp() : 0;
            Result<AggregationError, StationAggregateEntry[]> sortedResult = _accumulator!.BuildSortedResults();
            if (!sortedResult.TryGetValue(out StationAggregateEntry[]? entries))
            {
                AggregationError buildErr = sortedResult.TryGetError(out AggregationError err)
                    ? err
                    : new AggregationError(AggregationErrorCode.UnexpectedFailure, "Failed to finalize aggregation results.");
                FaultAndDispose(buildErr);
                return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(buildErr));
            }

            _sortedResults = entries;
            _accumulator.Dispose();
            _accumulator = null;
            _inputCompleted = true;
            Volatile.Write(ref _state, (int)SessionState.Completed);

            var summary = new AggregationSummary(_recordsProcessed, entries.Length);
            TryLogSessionCompleted(summary.LinesProcessed, summary.UniqueStations);

            if (_metricsEnabled)
            {
                long completeEnd = Stopwatch.GetTimestamp();
                if (_payloadDeliveredTimestamp == 0)
                {
                    _payloadDeliveredTimestamp = completeStart;
                }

                double payloadWallMs = Stopwatch.GetElapsedTime(_sessionCreatedTimestamp, completeEnd).TotalMilliseconds;
                double parseAndAccumulateMs = Stopwatch.GetElapsedTime(0, _parseAndAccumulateTicks).TotalMilliseconds;
                double avgRecordNs = _recordsProcessed > 0
                    ? (double)_parseAndAccumulateTicks * 1_000_000_000.0 / Stopwatch.Frequency / _recordsProcessed
                    : 0.0;

                _metrics = new AggregationMetrics(
                    _recordsProcessed,
                    entries.Length,
                    payloadWallMs,
                    parseAndAccumulateMs,
                    avgRecordNs,
                    ResponseGenerationMs: null,
                    TotalSessionMs: null);
                _hasMetrics = true;

                TryLogComputationMetrics(_recordsProcessed, payloadWallMs, parseAndAccumulateMs, avgRecordNs);
            }

            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Ok(summary));
        }
        catch (Exception ex)
        {
            TryLogUnexpectedFailure(ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while completing aggregation session.",
                _physicalLineNumber);
            FaultAndDispose(unexpectedErr);
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(unexpectedErr));
        }
        finally
        {
            ExitOperation();
        }
    }

    public async ValueTask<Result<AggregationError, Unit>> WriteResultsAsync(
        PipeWriter destination,
        CancellationToken cancellationToken = default)
    {
        if (!TryEnterOperation(out AggregationError opError))
        {
            return Result<AggregationError, Unit>.Err(opError);
        }

        try
        {
            var currentState = (SessionState)Volatile.Read(ref _state);
            if (currentState != SessionState.Completed || _sortedResults is null)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    $"Cannot write results while session is in state '{currentState}'."));
            }

            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (destination is null)
            {
                return Result<AggregationError, Unit>.Err(new AggregationError(
                    AggregationErrorCode.InvalidState,
                    "Destination PipeWriter must not be null."));
            }

            Result<AggregationError, Unit> writeResult = await _writer
                .WriteAsync(_sortedResults, destination, cancellationToken)
                .ConfigureAwait(false);

            if (writeResult.TryGetError(out AggregationError writeErr))
            {
                TryLogSessionFailed(writeErr);
                return Result<AggregationError, Unit>.Err(writeErr);
            }

            TryLogResultsWritten(_sortedResults.Length);

            if (_metricsEnabled)
            {
                long writeEnd = Stopwatch.GetTimestamp();
                double responseGenerationMs = Stopwatch.GetElapsedTime(_payloadDeliveredTimestamp, writeEnd).TotalMilliseconds;
                double totalSessionMs = Stopwatch.GetElapsedTime(_sessionCreatedTimestamp, writeEnd).TotalMilliseconds;

                _metrics = _metrics with
                {
                    ResponseGenerationMs = responseGenerationMs,
                    TotalSessionMs = totalSessionMs
                };

                TryLogResponseMetrics(_sortedResults.Length, responseGenerationMs, totalSessionMs);
            }

            return Result<AggregationError, Unit>.Ok(Unit.Value);
        }
        catch (OperationCanceledException)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.Canceled,
                "Result writing was canceled."));
        }
        catch (Exception ex)
        {
            TryLogUnexpectedFailure(ex);
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while writing JSONL results."));
        }
        finally
        {
            ExitOperation();
        }
    }

    public Result<AggregationError, IAsyncEnumerable<StationAggregateResult>> TryReadResults(
        CancellationToken cancellationToken = default)
    {
        int opState = Volatile.Read(ref _opState);
        var currentState = (SessionState)Volatile.Read(ref _state);
        if (opState is OpDisposePending or OpDisposed || currentState != SessionState.Completed || _sortedResults is null)
        {
            SessionState displayState = opState is OpDisposePending or OpDisposed
                ? SessionState.Disposed
                : currentState;
            return Result<AggregationError, IAsyncEnumerable<StationAggregateResult>>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                $"Cannot read results while session is in state '{displayState}'."));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Result<AggregationError, IAsyncEnumerable<StationAggregateResult>>.Err(new AggregationError(
                AggregationErrorCode.Canceled,
                "Result reading was canceled."));
        }

        return Result<AggregationError, IAsyncEnumerable<StationAggregateResult>>.Ok(
            new StationResultAsyncEnumerable(this, _sortedResults, cancellationToken));
    }

    public bool TryGetMetrics(out AggregationMetrics metrics)
    {
        int opState = Volatile.Read(ref _opState);
        var currentState = (SessionState)Volatile.Read(ref _state);
        if (opState is OpDisposePending or OpDisposed || !_metricsEnabled || !_hasMetrics || currentState != SessionState.Completed)
        {
            metrics = default;
            return false;
        }

        metrics = _metrics;
        return true;
    }

    public void Dispose()
    {
        while (true)
        {
            int current = Volatile.Read(ref _opState);
            if (current is OpDisposed or OpDisposePending)
            {
                return;
            }

            if (current == OpIdle)
            {
                if (Interlocked.CompareExchange(ref _opState, OpDisposed, OpIdle) == OpIdle)
                {
                    CleanupResources();
                    return;
                }

                continue;
            }

            if (Interlocked.CompareExchange(ref _opState, OpDisposePending, OpActive) == OpActive)
            {
                return;
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private readonly struct SessionLineConsumer(IJsonlRecordParser parser, IStationAccumulator accumulator) : IJsonlLineConsumer
    {
        public bool TryConsumeLine(
            ReadOnlySpan<byte> lineSpan,
            Span<byte> unescapeScratch,
            long physicalLineNumber,
            out AggregationError error)
        {
            Result<AggregationError, Unit> parseResult = parser.TryParseLine(
                lineSpan,
                unescapeScratch,
                physicalLineNumber,
                out ReadOnlySpan<byte> stationUtf8,
                out short temperatureTenths);

            if (parseResult.TryGetError(out error))
            {
                return false;
            }

            Result<AggregationError, Unit> recordResult = accumulator.TryRecord(
                stationUtf8,
                temperatureTenths,
                physicalLineNumber);
            if (recordResult.TryGetError(out error))
            {
                return false;
            }

            error = default;
            return true;
        }
    }

    private void FaultAndDispose(AggregationError error)
    {
        Volatile.Write(ref _state, (int)SessionState.Faulted);
        _accumulator?.Dispose();
        _accumulator = null;
        _sortedResults = null;
        _hasMetrics = false;
        _metrics = default;
        TryLogSessionFailed(error);
    }

    private void CleanupResources()
    {
        Volatile.Write(ref _state, (int)SessionState.Disposed);
        _accumulator?.Dispose();
        _accumulator = null;
        _sortedResults = null;
        _hasMetrics = false;
        _metrics = default;
        TryLogSessionDisposed();
    }

    private bool TryEnterOperation(out AggregationError error)
    {
        int prior = Interlocked.CompareExchange(ref _opState, OpActive, OpIdle);
        if (prior == OpIdle)
        {
            error = default;
            return true;
        }

        long line = Volatile.Read(ref _physicalLineNumber);
        error = prior == OpActive
            ? new AggregationError(
                AggregationErrorCode.InvalidState,
                "Concurrent operations on the same weather aggregator session are not supported.",
                line)
            : new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot access session after it has been disposed.",
                line);
        return false;
    }

    private void ExitOperation()
    {
        if (Interlocked.CompareExchange(ref _opState, OpIdle, OpActive) == OpDisposePending &&
            Interlocked.Exchange(ref _opState, OpDisposed) == OpDisposePending)
        {
            CleanupResources();
        }
    }

    private void TryLogSessionCreated()
    {
        try
        {
            WsasCoreLogMessages.SessionCreated(_logger, CorrelationId);
            if (_metricsEnabled)
            {
                WsasCoreLogMessages.SessionMetricsEnabledWarning(_logger, CorrelationId);
            }
        }
        catch
        {
            // Untrusted ILogger failures must not leak pooled buffers or abort lifecycle transitions.
        }
    }

    private void TryLogSessionCompleted(long linesProcessed, int uniqueStations)
    {
        try
        {
            WsasCoreLogMessages.SessionCompleted(_logger, CorrelationId, linesProcessed, uniqueStations);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogComputationMetrics(long recordsProcessed, double payloadWallMs, double parseAndAccumulateMs, double avgRecordNs)
    {
        try
        {
            WsasCoreLogMessages.SessionComputationMetrics(_logger, CorrelationId, recordsProcessed, payloadWallMs, parseAndAccumulateMs, avgRecordNs);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogResultsWritten(int uniqueStations)
    {
        try
        {
            WsasCoreLogMessages.ResultsWritten(_logger, CorrelationId, uniqueStations);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogResponseMetrics(int uniqueStations, double responseGenerationMs, double totalSessionMs)
    {
        try
        {
            WsasCoreLogMessages.SessionResponseMetrics(_logger, CorrelationId, uniqueStations, responseGenerationMs, totalSessionMs);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogSessionFailed(in AggregationError error)
    {
        try
        {
            WsasCoreLogMessages.SessionFailed(_logger, CorrelationId, error.Code, error.LineNumber, error.Message);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogSessionDisposed()
    {
        try
        {
            WsasCoreLogMessages.SessionDisposed(_logger, CorrelationId);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private void TryLogUnexpectedFailure(Exception exception)
    {
        try
        {
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, exception);
        }
        catch
        {
            // Swallow external logger failures.
        }
    }

    private sealed class StationResultAsyncEnumerable(
        WeatherAggregatorSession session,
        StationAggregateEntry[] entries,
        CancellationToken defaultToken) : IAsyncEnumerable<StationAggregateResult>
    {
        public IAsyncEnumerator<StationAggregateResult> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(session, entries, defaultToken, cancellationToken);

        private sealed class Enumerator(
            WeatherAggregatorSession session,
            StationAggregateEntry[] entries,
            CancellationToken defaultToken,
            CancellationToken enumerationToken)
            : IAsyncEnumerator<StationAggregateResult>
        {
            private int _index = -1;

            public StationAggregateResult Current
            {
                get
                {
                    ref readonly StationAggregateEntry entry = ref entries[_index];
                    return new StationAggregateResult(
                        entry.StationName,
                        Measurements.TenthsToDecimal(entry.MinTenths),
                        Measurements.TenthsToDecimal(entry.MeanTenths),
                        Measurements.TenthsToDecimal(entry.MaxTenths));
                }
            }

            public ValueTask<bool> MoveNextAsync()
            {
                defaultToken.ThrowIfCancellationRequested();
                enumerationToken.ThrowIfCancellationRequested();

                if ((SessionState)Volatile.Read(ref session._state) != SessionState.Completed)
                {
                    return ValueTask.FromResult(false);
                }

                int next = _index + 1;
                if (next >= entries.Length)
                {
                    return ValueTask.FromResult(false);
                }

                _index = next;
                return ValueTask.FromResult(true);
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
