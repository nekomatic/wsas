using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Errors;
using WSAS.Core.Services.Experiments.Pipeline;
using WSAS.Core.Services.Experiments.Primitives;
using WSAS.Core.Services.Experiments.Storage;
using WsasCoreLogMessages = WSAS.Core.Logging.WsasCoreLogMessages;

namespace WSAS.Core.Services;

/*
Session Lifecycle State Machine (_state — atomic lock-free CAS transitions)
===========================================================================

                       [T2] RollbackNullReader
               +---------------------------------------+
               |                                       |
               v                                       |
  [*] -[T0]-> Ready -[T1]-> Processing --[T3]-----> Completed --[T5]--> Disposed
                |             |   |                                        ^
                |             |   +--[T4]---------> Faulted ----[T5]-------+
                |             |                                            |
                |             +--[T6] (Dispose while active)               |
                |                     -> DisposePending --------[T7]-------+
                |                                                          |
                +-----------------------[T5] (Dispose before use)----------+

Transitions (centralized in TryTransition):
  [T0] ctor                                        : [*]              -> Ready
  [T1] SessionTrigger.StartProcess                 : Ready            -> Processing
  [T2] SessionTrigger.RollbackNullReader           : Processing       -> Ready           (non-faulting rollback)
  [T3] SessionTrigger.Complete                     : Processing       -> Completed       (metrics readable)
  [T4] SessionTrigger.Fault                        : Processing       -> Faulted
  [T5] SessionTrigger.Dispose (idle / terminal)    : Ready|Comp|Fault -> Disposed        (runs CleanupResources)
  [T6] SessionTrigger.Dispose (while active)       : Processing       -> DisposePending  (defers CleanupResources)
  [T7] RollbackNullReader | Complete | Fault       : DisposePending   -> Disposed        (runs CleanupResources)
*/
internal sealed class WeatherAggregatorSession : IWeatherAggregator
{
    private enum SessionState
    {
        Ready = 0,
        Processing = 1,
        DisposePending = 2,
        Completed = 3,
        Faulted = 4,
        Disposed = 5
    }

    private enum SessionTrigger
    {
        StartProcess,
        RollbackNullReader,
        Complete,
        Fault,
        Dispose
    }

    private readonly JsonlPipeline _pipeline;
    private readonly ILogger _logger;
    private readonly bool _metricsEnabled;
    private readonly long _sessionCreatedTimestamp;

    private Action<string>? _releaseCorrelationId;
    private int _state;
    private AggregationMetrics _metrics;
    private bool _hasMetrics;

    internal WeatherAggregatorSession(
        string correlationId,
        JsonlPipeline pipeline,
        ILogger logger,
        Action<string>? releaseCorrelationId = null,
        bool enableMetrics = false)
    {
        CorrelationId = correlationId;
        _pipeline = pipeline;
        _logger = logger;
        _releaseCorrelationId = releaseCorrelationId;
        _metricsEnabled = enableMetrics;
        // [T0] Initial state: [*] -> Ready.
        _state = (int)SessionState.Ready;

        if (_metricsEnabled)
        {
            _sessionCreatedTimestamp = Stopwatch.GetTimestamp();
        }

        SafeLog(() =>
        {
            WsasCoreLogMessages.SessionCreated(_logger, CorrelationId);
            if (_metricsEnabled)
            {
                WsasCoreLogMessages.SessionMetricsEnabledWarning(_logger, CorrelationId);
            }
        });
    }

    public string CorrelationId { get; }

    public async ValueTask<Result<AggregationError, AggregationResult>> ProcessAsync(
        PipeReader reader,
        CancellationToken cancellationToken = default)
    {
        // [T1] Enter active run: Ready -> Processing (or reject concurrent/completed/faulted/disposed calls).
        if (!TryTransition(SessionTrigger.StartProcess, out SessionState priorState, out _, out CoreSessionError entryError))
        {
            CoreSessionErrorCode internalCode = entryError.Code;
            string diagnostic = entryError.Message;
            SafeLog(() => WsasCoreLogMessages.IllegalSessionTransition(_logger, CorrelationId, priorState.ToString(), internalCode, diagnostic));
            return Result<AggregationError, AggregationResult>.Err(CoreErrorMapper.ToPublicError(entryError));
        }

        // Default exit trigger is [T4] (Processing -> Faulted) unless overridden to [T2] or [T3].
        SessionTrigger exitTrigger = SessionTrigger.Fault;
        try
        {
            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (reader is null)
            {
                // [T2] Non-faulting argument guard: roll back Processing -> Ready on exit.
                exitTrigger = SessionTrigger.RollbackNullReader;
                return Err(CoreSessionErrorCode.InvalidArgument, "Input PipeReader must not be null.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                var cancelCoreErr = new CoreSessionError(
                    CoreSessionErrorCode.Canceled,
                    "Aggregation processing was canceled.");
                AggregationError publicCancelErr = CoreErrorMapper.ToPublicError(cancelCoreErr);
                RecordFault(publicCancelErr, cancelCoreErr.Message);
                return Result<AggregationError, AggregationResult>.Err(publicCancelErr);
            }

            Result<PipelineError, PipelineSummary> pipelineResult = await _pipeline
                .ProcessAsync(
                    reader,
                    cancellationToken,
                    completeReader: false,
                    enableMetrics: _metricsEnabled,
                    rethrowIoExceptions: true)
                .ConfigureAwait(false);

            if (!pipelineResult.TryUnwrap(out PipelineSummary summary, out PipelineError pipelineError))
            {
                AggregationError publicError = CoreErrorMapper.ToPublicError(pipelineError);
                RecordFault(publicError, pipelineError.Message);
                return Result<AggregationError, AggregationResult>.Err(publicError);
            }

            ImmutableArray<StationAggregateResult> stations = MapStations(summary.Stations);
            var result = new AggregationResult(summary.LinesProcessed, stations);
            SafeLog(() => WsasCoreLogMessages.SessionCompleted(_logger, CorrelationId, result.LinesProcessed, result.UniqueStations));

            if (_metricsEnabled)
            {
                long completeEnd = Stopwatch.GetTimestamp();
                double payloadWallMs = Stopwatch.GetElapsedTime(_sessionCreatedTimestamp, completeEnd).TotalMilliseconds;
                double parseAndAccumulateMs = Stopwatch.GetElapsedTime(0, summary.ParseAndAccumulateTicks).TotalMilliseconds;
                double avgRecordNs = summary.LinesProcessed > 0
                    ? (double)summary.ParseAndAccumulateTicks * 1_000_000_000.0 / Stopwatch.Frequency / summary.LinesProcessed
                    : 0.0;

                _metrics = new AggregationMetrics(
                    summary.LinesProcessed,
                    result.UniqueStations,
                    payloadWallMs,
                    parseAndAccumulateMs,
                    avgRecordNs);
                _hasMetrics = true;

                SafeLog(() => WsasCoreLogMessages.SessionComputationMetrics(
                    _logger,
                    CorrelationId,
                    summary.LinesProcessed,
                    payloadWallMs,
                    parseAndAccumulateMs,
                    avgRecordNs));
            }

            // [T3] Success: commit Processing -> Completed in finally (after _metrics/_hasMetrics are published).
            exitTrigger = SessionTrigger.Complete;
            return Result<AggregationError, AggregationResult>.Ok(result);
        }
        catch (IOException ex)
        {
            // [T4] Transport-level IOExceptions (including host HTTP framing/limit exceptions on caller-owned PipeReaders)
            // leave exitTrigger = SessionTrigger.Fault and propagate to the caller that owns the PipeReader.
            _hasMetrics = false;
            _metrics = default;
            SafeLog(() => WsasCoreLogMessages.SessionTransportInterrupted(_logger, CorrelationId, ex.GetType().Name, ex.Message));
            throw;
        }
        catch (Exception ex)
        {
            // [T4] Unexpected internal exception: log EventId 1005 and exit via SessionTrigger.Fault.
            SafeLog(() => WsasCoreLogMessages.UnexpectedFailure(_logger, CorrelationId, ex));
            AggregationError publicErr = CoreErrorMapper.ToPublicError(
                new CoreSessionError(CoreSessionErrorCode.UnexpectedException, "Unexpected failure while processing aggregation input."));
            RecordFault(publicErr, ex.Message);
            return Result<AggregationError, AggregationResult>.Err(publicErr);
        }
        finally
        {
            // Commit [T2]/[T3]/[T4], or complete deferred [T7] (DisposePending -> Disposed) if Dispose raced in.
            bool transitioned = TryTransition(exitTrigger, out _, out bool runCleanup, out _);
            Debug.Assert(transitioned, $"Unexpected illegal exit transition '{exitTrigger}'.");
            if (runCleanup)
            {
                CleanupResources();
            }
        }
    }

    public bool TryGetMetrics(out AggregationMetrics metrics)
    {
        // Read guard: metrics are published before [T3] and visible only while in SessionState.Completed.
        if (!_metricsEnabled || !_hasMetrics || Volatile.Read(ref _state) != (int)SessionState.Completed)
        {
            metrics = default;
            return false;
        }

        metrics = _metrics;
        return true;
    }

    public void Dispose()
    {
        // [T5] Ready|Completed|Faulted -> Disposed (runCleanup = true);
        // [T6] Processing -> DisposePending (runCleanup = false);
        // Disposed|DisposePending -> idempotent no-op.
        if (TryTransition(SessionTrigger.Dispose, out _, out bool runCleanup, out _) && runCleanup)
        {
            CleanupResources();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private bool TryTransition(
        SessionTrigger trigger,
        out SessionState priorState,
        out bool runCleanup,
        out CoreSessionError error)
    {
        while (true)
        {
            var current = (SessionState)Volatile.Read(ref _state);
            (SessionState Next, bool Cleanup)? move = (current, trigger) switch
            {
                (SessionState.Ready, SessionTrigger.StartProcess) => (SessionState.Processing, false), // [T1]
                (SessionState.Processing, SessionTrigger.RollbackNullReader) => (SessionState.Ready, false), // [T2]
                (SessionState.Processing, SessionTrigger.Complete) => (SessionState.Completed, false), // [T3]
                (SessionState.Processing, SessionTrigger.Fault) => (SessionState.Faulted, false), // [T4]
                (SessionState.Ready or SessionState.Completed or SessionState.Faulted,
                    SessionTrigger.Dispose) => (SessionState.Disposed, true), // [T5]
                (SessionState.Processing, SessionTrigger.Dispose) => (SessionState.DisposePending, false), // [T6]
                (SessionState.DisposePending,
                    SessionTrigger.RollbackNullReader or SessionTrigger.Complete or SessionTrigger.Fault)
                    => (SessionState.Disposed, true), // [T7]
                _ => null
            };

            if (move is null)
            {
                priorState = current;
                runCleanup = false;
                error = BuildIllegalTransitionError(current, trigger);
                return false;
            }

            if (Interlocked.CompareExchange(ref _state, (int)move.Value.Next, (int)current) == (int)current)
            {
                priorState = current;
                runCleanup = move.Value.Cleanup;
                error = default;
                return true;
            }
        }
    }

    private static CoreSessionError BuildIllegalTransitionError(SessionState current, SessionTrigger trigger)
    {
        if (trigger != SessionTrigger.StartProcess)
        {
            return default;
        }

        return current switch
        {
            SessionState.Processing or SessionState.DisposePending =>
                new CoreSessionError(CoreSessionErrorCode.ConcurrentSessionAccess, "Concurrent operations on the same weather aggregator session are not supported."),
            SessionState.Disposed => new CoreSessionError(
                CoreSessionErrorCode.SessionDisposed, "Cannot access session after it has been disposed."),
            SessionState.Completed => new CoreSessionError(
                CoreSessionErrorCode.InvalidSessionTransition, "Cannot process input because this session has already completed."),
            SessionState.Faulted => new CoreSessionError(
                CoreSessionErrorCode.InvalidSessionTransition, "Cannot process input because this session has faulted."),
            _ => new CoreSessionError(
                CoreSessionErrorCode.InvalidSessionTransition, "Cannot process input in the current session state.")
        };
    }

    private void RecordFault(in AggregationError publicError, string internalDiagnostic)
    {
        _hasMetrics = false;
        _metrics = default;
        AggregationErrorCode code = publicError.Code;
        long lineNumber = publicError.LineNumber;
        SafeLog(() => WsasCoreLogMessages.SessionFailed(_logger, CorrelationId, code, lineNumber, internalDiagnostic));
    }

    private void CleanupResources()
    {
        _hasMetrics = false;
        _metrics = default;

        Action<string>? release = Interlocked.Exchange(ref _releaseCorrelationId, null);
        if (release is not null)
        {
            try
            {
                release(CorrelationId);
            }
            catch
            {
                // Swallow callback errors during disposal.
            }
        }

        SafeLog(() => WsasCoreLogMessages.SessionDisposed(_logger, CorrelationId));
    }

    private static ImmutableArray<StationAggregateResult> MapStations(ImmutableArray<StationSummary> summaries)
    {
        if (summaries.IsDefaultOrEmpty)
        {
            return ImmutableArray<StationAggregateResult>.Empty;
        }

        var results = new StationAggregateResult[summaries.Length];
        for (int i = 0; i < summaries.Length; i++)
        {
            StationSummary summary = summaries[i];
            results[i] = new StationAggregateResult(
                summary.StationName,
                summary.Min,
                summary.Mean,
                summary.Max);
        }

        return ImmutableCollectionsMarshal.AsImmutableArray(results);
    }

    private static Result<AggregationError, AggregationResult> Err(CoreSessionErrorCode code, string message)
        => Result<AggregationError, AggregationResult>.Err(
            CoreErrorMapper.ToPublicError(new CoreSessionError(code, message)));

    private static void SafeLog(Action logAction)
    {
        try
        {
            logAction();
        }
        catch
        {
            // Swallow external logger failures so untrusted loggers never abort lifecycle transitions.
        }
    }
}
