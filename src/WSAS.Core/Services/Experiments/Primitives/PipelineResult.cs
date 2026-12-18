using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments.Primitives;

/// <summary>
/// Provides factory and extension helpers for constructing, propagating, and unwrapping
/// <see cref="Result{TErr, TVal}"/> values carrying <see cref="PipelineError"/> failures.
/// </summary>
internal static class PipelineResult
{
    /// <summary>
    /// Creates a successful <see cref="Result{TErr, TVal}"/> wrapping the specified payload value.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable type of the success payload.</typeparam>
    /// <param name="value">The success value to wrap.</param>
    /// <returns>A success <see cref="Result{TErr, TVal}"/> containing <paramref name="value"/>.</returns>
    public static Result<PipelineError, TVal> Ok<TVal>(TVal value)
        where TVal : notnull
        => Result<PipelineError, TVal>.Ok(value);

    /// <summary>
    /// Creates a successful <see cref="Result{TErr, TVal}"/> carrying <see cref="Unit.Value"/> for operations with no return payload.
    /// </summary>
    /// <returns>A success <see cref="Result{TErr, TVal}"/> containing <see cref="Unit.Value"/>.</returns>
    public static Result<PipelineError, Unit> Ok()
        => Result<PipelineError, Unit>.Ok(Unit.Value);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> containing a new <see cref="PipelineError"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="code">The machine-readable <see cref="PipelineErrorCode"/> classifying the failure.</param>
    /// <param name="message">A human-readable diagnostic description of the failure.</param>
    /// <param name="lineNumber">The 1-based JSONL line number where the failure occurred, or <c>0</c> for stream-level errors.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> carrying the constructed <see cref="PipelineError"/>.</returns>
    public static Result<PipelineError, TVal> Err<TVal>(PipelineErrorCode code, string message, long lineNumber = 0)
        where TVal : notnull
        => Result<PipelineError, TVal>.Err(new PipelineError(code, message, lineNumber));

    /// <summary>
    /// Wraps an existing <see cref="PipelineError"/> into a failed <see cref="Result{TErr, TVal}"/> of a target value type,
    /// enabling concise error propagation across pipeline stages with different success types.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type of the target result.</typeparam>
    /// <param name="error">The existing <see cref="PipelineError"/> to propagate.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> containing <paramref name="error"/>.</returns>
    public static Result<PipelineError, TVal> ToErr<TVal>(this PipelineError error)
        where TVal : notnull
        => Result<PipelineError, TVal>.Err(error);

    /// <summary>
    /// Extracts either the success value or the <see cref="PipelineError"/> from a <see cref="Result{TErr, TVal}"/> in a single call.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type stored in <paramref name="result"/>.</typeparam>
    /// <param name="result">The result instance to inspect and unwrap.</param>
    /// <param name="value">
    /// When this method returns <see langword="true"/>, contains the unwrapped success value;
    /// when it returns <see langword="false"/>, contains <see langword="default"/>.
    /// </param>
    /// <param name="error">
    /// When this method returns <see langword="false"/>, contains the unwrapped <see cref="PipelineError"/>;
    /// when it returns <see langword="true"/>, contains <see langword="default"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="result"/> holds a success value;
    /// <see langword="false"/> if <paramref name="result"/> holds a <see cref="PipelineError"/>.
    /// </returns>
    public static bool TryUnwrap<TVal>(
        this Result<PipelineError, TVal> result,
        out TVal value,
        out PipelineError error)
        where TVal : notnull
    {
        if (result.TryGetValue(out TVal? okValue))
        {
            value = okValue;
            error = default;
            return true;
        }

        result.TryGetError(out error);
        value = default!;
        return false;
    }

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.MalformedJson"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of the JSON syntax or schema violation.</param>
    /// <param name="lineNumber">The 1-based JSONL line number where the malformed JSON was encountered, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.MalformedJson"/>.</returns>
    public static Result<PipelineError, TVal> MalformedJson<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.MalformedJson, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.InvalidStationName"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of why the station name failed decoding, UTF-8 validation, or length constraints.</param>
    /// <param name="lineNumber">The 1-based JSONL line number containing the invalid station name, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.InvalidStationName"/>.</returns>
    public static Result<PipelineError, TVal> InvalidStationName<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.InvalidStationName, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.InvalidTemperature"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of why the temperature token failed format or range validation.</param>
    /// <param name="lineNumber">The 1-based JSONL line number containing the invalid temperature, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.InvalidTemperature"/>.</returns>
    public static Result<PipelineError, TVal> InvalidTemperature<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.InvalidTemperature, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.LineTooLong"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of the exceeded maximum line byte limit.</param>
    /// <param name="lineNumber">The 1-based JSONL line number of the oversized line, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.LineTooLong"/>.</returns>
    public static Result<PipelineError, TVal> LineTooLong<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.LineTooLong, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.StationLimitExceeded"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of the exceeded unique station capacity limit.</param>
    /// <param name="lineNumber">The 1-based JSONL line number that attempted to introduce the excess station, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.StationLimitExceeded"/>.</returns>
    public static Result<PipelineError, TVal> StationLimitExceeded<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.StationLimitExceeded, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.RecordLimitExceeded"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of the exceeded maximum total record limit.</param>
    /// <param name="lineNumber">The 1-based JSONL line number that exceeded the configured record limit, or <c>0</c> if not line-scoped.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.RecordLimitExceeded"/>.</returns>
    public static Result<PipelineError, TVal> RecordLimitExceeded<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.RecordLimitExceeded, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.Canceled"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A diagnostic cancellation message; defaults to <c>"Pipeline execution was canceled."</c>.</param>
    /// <param name="lineNumber">The 1-based JSONL line number at cancellation, or <c>0</c> for stream-level cancellation.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.Canceled"/>.</returns>
    public static Result<PipelineError, TVal> Canceled<TVal>(string message = "Pipeline execution was canceled.", long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.Canceled, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.StreamReadFailed"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A description of the underlying stream or <see cref="System.IO.Pipelines.PipeReader"/> I/O failure.</param>
    /// <param name="lineNumber">The 1-based JSONL line number if applicable, or <c>0</c> for transport-level read failures.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.StreamReadFailed"/>.</returns>
    public static Result<PipelineError, TVal> StreamReadFailed<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.StreamReadFailed, message, lineNumber);

    /// <summary>
    /// Creates a failed <see cref="Result{TErr, TVal}"/> with <see cref="PipelineErrorCode.InternalInvariantViolation"/>.
    /// </summary>
    /// <typeparam name="TVal">The non-nullable success value type expected by the caller.</typeparam>
    /// <param name="message">A diagnostic description of the violated internal contract or buffer invariant.</param>
    /// <param name="lineNumber">The 1-based JSONL line number if applicable, or <c>0</c> for stream-level invariant violations.</param>
    /// <returns>A failed <see cref="Result{TErr, TVal}"/> with error code <see cref="PipelineErrorCode.InternalInvariantViolation"/>.</returns>
    public static Result<PipelineError, TVal> InternalInvariantViolation<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.InternalInvariantViolation, message, lineNumber);
}
