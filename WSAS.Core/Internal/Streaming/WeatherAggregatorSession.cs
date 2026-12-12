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
    private const int StackCopyThreshold = 1_024;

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
    private long _lineNumber;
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
                _lineNumber)));
        }

        if (_inputCompleted)
        {
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(new AggregationError(
                AggregationErrorCode.InvalidState,
                "Cannot push additional chunks after final stream chunk was already processed.",
                _lineNumber)));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            var cancelErr = new AggregationError(
                AggregationErrorCode.Canceled,
                "Input push was canceled.",
                _lineNumber);
            FaultAndDispose(cancelErr);
            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(cancelErr));
        }

        try
        {
            SequencePosition consumed = utf8Chunk.Start;
            if (!TryProcessChunk(utf8Chunk, isCompleted, ref consumed, out AggregationError error))
            {
                FaultAndDispose(error);
                return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Err(error));
            }

            return ValueTask.FromResult(Result<AggregationError, SequencePosition>.Ok(consumed));
        }
        catch (Exception ex)
        {
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while processing input chunk.",
                _lineNumber);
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
                _lineNumber)));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            var cancelErr = new AggregationError(
                AggregationErrorCode.Canceled,
                "Aggregation completion was canceled.",
                _lineNumber);
            FaultAndDispose(cancelErr);
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Err(cancelErr));
        }

        if (_hasUnconsumedTail)
        {
            var tailErr = new AggregationError(
                AggregationErrorCode.InvalidState,
                "Unconsumed partial line remains; pass isCompleted: true on the final PushAsync call before completing.",
                _lineNumber + 1);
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

            var summary = new AggregationSummary(_lineNumber, entries.Length);
            WsasCoreLogMessages.SessionCompleted(_logger, CorrelationId, summary.LinesProcessed, summary.UniqueStations);
            return ValueTask.FromResult(Result<AggregationError, AggregationSummary>.Ok(summary));
        }
        catch (Exception ex)
        {
            WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex);
            var unexpectedErr = new AggregationError(
                AggregationErrorCode.UnexpectedFailure,
                "Unexpected failure while completing aggregation session.",
                _lineNumber);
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

    private bool TryProcessChunk(
        ReadOnlySequence<byte> utf8Chunk,
        bool isCompleted,
        ref SequencePosition consumed,
        out AggregationError error)
    {
        error = default;
        Span<byte> unescapeScratch = stackalloc byte[JsonlRecordParser.MaxEscapedStationNameBytes];

        var reader = new SequenceReader<byte>(utf8Chunk);
        while (reader.TryReadTo(out ReadOnlySequence<byte> line, (byte)'\n', advancePastDelimiter: true))
        {
            _lineNumber++;
            if (!TryProcessSingleLine(line, unescapeScratch, _lineNumber, out error))
            {
                return false;
            }
        }

        consumed = reader.Position;
        ReadOnlySequence<byte> remaining = utf8Chunk.Slice(consumed);

        if (isCompleted)
        {
            if (!remaining.IsEmpty)
            {
                _lineNumber++;
                if (!TryProcessSingleLine(remaining, unescapeScratch, _lineNumber, out error))
                {
                    return false;
                }

                consumed = utf8Chunk.End;
            }

            _hasUnconsumedTail = false;
            _inputCompleted = true;
            return true;
        }

        if (remaining.Length > _options.MaxLineBytes)
        {
            error = new AggregationError(
                AggregationErrorCode.LineTooLong,
                $"Line exceeds maximum allowed length of {_options.MaxLineBytes} bytes.",
                _lineNumber + 1);
            return false;
        }

        _hasUnconsumedTail = !remaining.IsEmpty;
        return true;
    }

    private bool TryProcessSingleLine(
        ReadOnlySequence<byte> lineSequence,
        Span<byte> unescapeScratch,
        long lineNumber,
        out AggregationError error)
    {
        if (lineSequence.Length > _options.MaxLineBytes)
        {
            error = new AggregationError(
                AggregationErrorCode.LineTooLong,
                $"Line exceeds maximum allowed length of {_options.MaxLineBytes} bytes.",
                lineNumber);
            return false;
        }

        if (lineSequence.IsSingleSegment)
        {
            ReadOnlySpan<byte> span = lineSequence.FirstSpan;
            if (!span.IsEmpty && span[^1] == (byte)'\r')
            {
                span = span[..^1];
            }

            return TryParseAndRecordLine(span, unescapeScratch, lineNumber, out error);
        }

        int lineLength = (int)lineSequence.Length;
        if (lineLength <= StackCopyThreshold)
        {
            Span<byte> stackLine = stackalloc byte[lineLength];
            lineSequence.CopyTo(stackLine);
            ReadOnlySpan<byte> span = stackLine;
            if (!span.IsEmpty && span[^1] == (byte)'\r')
            {
                span = span[..^1];
            }

            return TryParseAndRecordLine(span, unescapeScratch, lineNumber, out error);
        }

        byte[] rented = ArrayPool<byte>.Shared.Rent(lineLength);
        try
        {
            Span<byte> rentedSpan = rented.AsSpan(0, lineLength);
            lineSequence.CopyTo(rentedSpan);
            ReadOnlySpan<byte> span = rentedSpan;
            if (!span.IsEmpty && span[^1] == (byte)'\r')
            {
                span = span[..^1];
            }

            return TryParseAndRecordLine(span, unescapeScratch, lineNumber, out error);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented, clearArray: false);
        }
    }

    private bool TryParseAndRecordLine(
        ReadOnlySpan<byte> lineSpan,
        Span<byte> unescapeScratch,
        long lineNumber,
        out AggregationError error)
    {
        Result<AggregationError, Unit> parseResult = _parser.TryParseLine(
            lineSpan,
            unescapeScratch,
            lineNumber,
            out ReadOnlySpan<byte> stationUtf8,
            out short temperatureTenths);

        if (parseResult.TryGetError(out error))
        {
            return false;
        }

        Result<AggregationError, Unit> recordResult = _accumulator!.TryRecord(stationUtf8, temperatureTenths, lineNumber);
        if (recordResult.TryGetError(out error))
        {
            return false;
        }

        error = default;
        return true;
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
