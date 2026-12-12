using System.Buffers;
using System.IO.Pipelines;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Logging;
using WSAS.Core.Internal.Math;
using WSAS.Core.Internal.Models;
using WSAS.Core.Internal.Parsing;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Options;

namespace WSAS.Core.Internal.Streaming;

internal sealed class WeatherAggregatorSession : IWeatherAggregator
{
    private enum SessionState
    {
        AcceptingInput,
        Completed,
        Faulted,
        Disposed
    }

    private readonly IJsonlRecordParser _parser;
    private readonly IJsonlResultWriter _writer;
    private readonly WsasCoreOptions _options;
    private readonly ILogger _logger;

    private IStationAccumulator? _accumulator;
    private StationAggregateEntry[]? _sortedResults;
    private SessionState _state;
    private long _physicalLineNumber;
    private long _recordsProcessed;
    private bool _inputCompleted;
    private bool _hasUnconsumedTail;

    internal WeatherAggregatorSession(
        string correlationId,
        IJsonlRecordParser parser,
        IStationAccumulator accumulator,
        IJsonlResultWriter writer,
        WsasCoreOptions options,
        ILogger logger)
    {
        CorrelationId = correlationId;
        _parser = parser;
        _accumulator = accumulator;
        _writer = writer;
        _options = options;
        _logger = logger;
        _state = SessionState.AcceptingInput;

        WsasCoreLogMessages.SessionCreated(_logger, CorrelationId);
    }

    public string CorrelationId { get; }

    public ValueTask<Result<AggregationError, SequencePosition>> PushAsync(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted = false,
        CancellationToken cancellationToken = default)
    {
        if (_state != SessionState.AcceptingInput)
        {
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                $"Cannot push input while session is in state '{_state}'.",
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

        try
        {
            Span<byte> unescapeScratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];
            var consumer = new SessionLineConsumer(_parser, _accumulator!);

            if (!JsonlFramingAlgorithms.ProcessChunk(
                    utf8Chunk,
                    isCompleted,
                    _options.MaxLineBytes,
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

            if (isCompleted)
            {
                _inputCompleted = true;
            }

            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Ok(consumed));
        }
        catch (Exception ex)
        {
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while processing input chunk.",
                _physicalLineNumber);
            FaultAndDispose(unexpectedErr);
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(unexpectedErr));
        }
    }

    public ValueTask<Result<AggregationError, AggregationSummary>> CompleteAsync(
        CancellationToken cancellationToken = default)
    {
        if (_state != SessionState.AcceptingInput)
        {
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                $"Cannot complete session in state '{_state}'.",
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

        try
        {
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
            _state = SessionState.Completed;

            var summary = new AggregationSummary(_recordsProcessed, entries.Length);
            WsasCoreLogMessages.SessionCompleted(_logger, CorrelationId, summary.LinesProcessed, summary.UniqueStations);
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Ok(summary));
        }
        catch (Exception ex)
        {
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while completing aggregation session.",
                _physicalLineNumber);
            FaultAndDispose(unexpectedErr);
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(unexpectedErr));
        }
    }

    public async ValueTask<Result<AggregationError, Unit>> WriteResultsAsync(
        PipeWriter destination,
        CancellationToken cancellationToken = default)
    {
        if (_state != SessionState.Completed || _sortedResults is null)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                $"Cannot write results while session is in state '{_state}'."));
        }

        if (destination is null)
        {
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Destination PipeWriter must not be null."));
        }

        try
        {
            Result<AggregationError, Unit> writeResult = await _writer
                .WriteAsync(_sortedResults, destination, cancellationToken)
                .ConfigureAwait(false);

            if (writeResult.TryGetError(out AggregationError writeErr))
            {
                WsasCoreLogMessages.SessionFailed(_logger, CorrelationId, writeErr.Code, writeErr.LineNumber, writeErr.Message);
                return Result<AggregationError, Unit>.Err(writeErr);
            }

            WsasCoreLogMessages.ResultsWritten(_logger, CorrelationId, _sortedResults.Length);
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
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex);
            return Result<AggregationError, Unit>.Err(new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while writing JSONL results."));
        }
    }

    public Result<AggregationError, IAsyncEnumerable<StationAggregateResult>> TryReadResults(
        CancellationToken cancellationToken = default)
    {
        if (_state != SessionState.Completed || _sortedResults is null)
        {
            return Result<AggregationError, IAsyncEnumerable<StationAggregateResult>>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                $"Cannot read results while session is in state '{_state}'."));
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

    public void Dispose()
    {
        if (_state == SessionState.Disposed)
        {
            return;
        }

        _state = SessionState.Disposed;
        _accumulator?.Dispose();
        _accumulator = null;
        _sortedResults = null;
        WsasCoreLogMessages.SessionDisposed(_logger, CorrelationId);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private readonly struct SessionLineConsumer : IJsonlLineConsumer
    {
        private readonly IJsonlRecordParser _parser;
        private readonly IStationAccumulator _accumulator;

        public SessionLineConsumer(IJsonlRecordParser parser, IStationAccumulator accumulator)
        {
            _parser = parser;
            _accumulator = accumulator;
        }

        public bool TryConsumeLine(
            ReadOnlySpan<byte> lineSpan,
            Span<byte> unescapeScratch,
            long physicalLineNumber,
            out AggregationError error)
        {
            Result<AggregationError, Unit> parseResult = _parser.TryParseLine(
                lineSpan,
                unescapeScratch,
                physicalLineNumber,
                out ReadOnlySpan<byte> stationUtf8,
                out short temperatureTenths);

            if (parseResult.TryGetError(out error))
            {
                return false;
            }

            Result<AggregationError, Unit> recordResult = _accumulator.TryRecord(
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
        _state = SessionState.Faulted;
        _accumulator?.Dispose();
        _accumulator = null;
        _sortedResults = null;
        WsasCoreLogMessages.SessionFailed(_logger, CorrelationId, error.Code, error.LineNumber, error.Message);
    }

    private sealed class StationResultAsyncEnumerable : IAsyncEnumerable<StationAggregateResult>
    {
        private readonly WeatherAggregatorSession _session;
        private readonly StationAggregateEntry[] _entries;
        private readonly CancellationToken _defaultToken;

        public StationResultAsyncEnumerable(
            WeatherAggregatorSession session,
            StationAggregateEntry[] entries,
            CancellationToken defaultToken)
        {
            _session = session;
            _entries = entries;
            _defaultToken = defaultToken;
        }

        public IAsyncEnumerator<StationAggregateResult> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(_session, _entries, _defaultToken, cancellationToken);

        private sealed class Enumerator : IAsyncEnumerator<StationAggregateResult>
        {
            private readonly WeatherAggregatorSession _session;
            private readonly StationAggregateEntry[] _entries;
            private readonly CancellationToken _defaultToken;
            private readonly CancellationToken _enumerationToken;
            private int _index = -1;

            public Enumerator(
                WeatherAggregatorSession session,
                StationAggregateEntry[] entries,
                CancellationToken defaultToken,
                CancellationToken enumerationToken)
            {
                _session = session;
                _entries = entries;
                _defaultToken = defaultToken;
                _enumerationToken = enumerationToken;
            }

            public StationAggregateResult Current
            {
                get
                {
                    ref readonly StationAggregateEntry entry = ref _entries[_index];
                    return new StationAggregateResult(
                        entry.StationName,
                        TemperatureMath.TenthsToDecimal(entry.MinTenths),
                        TemperatureMath.TenthsToDecimal(entry.MeanTenths),
                        TemperatureMath.TenthsToDecimal(entry.MaxTenths));
                }
            }

            public ValueTask<bool> MoveNextAsync()
            {
                _defaultToken.ThrowIfCancellationRequested();
                _enumerationToken.ThrowIfCancellationRequested();

                if (_session._state != SessionState.Completed)
                {
                    return ValueTask.FromResult(false);
                }

                int next = _index + 1;
                if (next >= _entries.Length)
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
