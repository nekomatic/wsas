namespace WSAS.Core.Services.Experiments.Primitives;

/// <summary>
/// Represents the three-way outcome of an incremental single-pass parsing step over a <see cref="System.Buffers.SequenceReader{T}"/>.
/// </summary>
internal enum ParseStepStatus
{
    /// <summary>
    /// The step matched and consumed a complete token, producing a valid payload in <see cref="ParseStep{TVal}.Value"/>.
    /// </summary>
    Ok = 0,

    /// <summary>
    /// The input sequence ended mid-token before EOF; the caller should retain unconsumed bytes from the record start and read more data.
    /// </summary>
    NeedMoreData = 1,

    /// <summary>
    /// The step encountered invalid syntax, data, or a configured limit; details are stored in <see cref="ParseStep{TVal}.Error"/>.
    /// </summary>
    Error = 2
}

/// <summary>
/// Zero-allocation value type carrying the outcome of an incremental single-pass parsing step:
/// a parsed value (<see cref="ParseStepStatus.Ok"/>), a request for more input (<see cref="ParseStepStatus.NeedMoreData"/>),
/// or a structured failure (<see cref="ParseStepStatus.Error"/>).
/// </summary>
/// <typeparam name="TVal">The non-nullable payload type produced when <see cref="Status"/> is <see cref="ParseStepStatus.Ok"/>.</typeparam>
internal readonly struct ParseStep<TVal>
    where TVal : notnull
{
    /// <summary>
    /// Gets the three-way outcome status of this parsing step.
    /// </summary>
    public ParseStepStatus Status { get; }

    /// <summary>
    /// Gets the parsed payload value when <see cref="IsOk"/> is <see langword="true"/>; otherwise <see langword="default"/>.
    /// </summary>
    public TVal Value { get; }

    /// <summary>
    /// Gets the structured <see cref="PipelineError"/> when <see cref="Status"/> is <see cref="ParseStepStatus.Error"/>; otherwise <see langword="default"/>.
    /// </summary>
    public PipelineError Error { get; }

    private ParseStep(ParseStepStatus status, TVal value, PipelineError error)
    {
        Status = status;
        Value = value;
        Error = error;
    }

    /// <summary>
    /// Gets a value indicating whether this step completed successfully with a valid <see cref="Value"/>.
    /// </summary>
    public bool IsOk => Status == ParseStepStatus.Ok;

    /// <summary>
    /// Gets a value indicating whether more bytes are required from the underlying stream to complete this step.
    /// </summary>
    public bool IsNeedMoreData => Status == ParseStepStatus.NeedMoreData;

    /// <summary>
    /// Extracts the parsed value when <see cref="IsOk"/> is <see langword="true"/>, or projects the
    /// <see cref="ParseStepStatus.NeedMoreData"/> / <see cref="ParseStepStatus.Error"/> outcome to a target step type.
    /// </summary>
    /// <typeparam name="TOut">The non-nullable payload type of the target failure step.</typeparam>
    /// <param name="value">When this method returns <see langword="true"/>, contains <see cref="Value"/>; otherwise <see langword="default"/>.</param>
    /// <param name="failure">
    /// When this method returns <see langword="false"/>, contains a <see cref="ParseStep{TOut}"/> carrying the propagated
    /// <see cref="ParseStepStatus.NeedMoreData"/> or <see cref="Error"/>; otherwise <see langword="default"/>.
    /// </param>
    /// <returns><see langword="true"/> if this step succeeded; otherwise <see langword="false"/>.</returns>
    public bool TryUnwrap<TOut>(out TVal value, out ParseStep<TOut> failure)
        where TOut : notnull
    {
        if (IsOk)
        {
            value = Value;
            failure = default;
            return true;
        }

        value = default!;
        failure = IsNeedMoreData ? ParseStep<TOut>.NeedMoreData() : ParseStep<TOut>.Err(Error);
        return false;
    }

    /// <summary>
    /// Creates a successful <see cref="ParseStep{TVal}"/> carrying the specified parsed value.
    /// </summary>
    /// <param name="value">The parsed payload value.</param>
    /// <returns>A <see cref="ParseStep{TVal}"/> with <see cref="Status"/> set to <see cref="ParseStepStatus.Ok"/>.</returns>
    public static ParseStep<TVal> Ok(TVal value) => new(ParseStepStatus.Ok, value, default);

    /// <summary>
    /// Creates a <see cref="ParseStep{TVal}"/> signaling that the current buffer ended mid-token before EOF
    /// and additional bytes must be read before retrying the record.
    /// </summary>
    /// <returns>A <see cref="ParseStep{TVal}"/> with <see cref="Status"/> set to <see cref="ParseStepStatus.NeedMoreData"/>.</returns>
    public static ParseStep<TVal> NeedMoreData() => new(ParseStepStatus.NeedMoreData, default!, default);

    /// <summary>
    /// Creates a failed <see cref="ParseStep{TVal}"/> wrapping an existing <see cref="PipelineError"/>.
    /// </summary>
    /// <param name="error">The structured error describing the parsing or validation failure.</param>
    /// <returns>A <see cref="ParseStep{TVal}"/> with <see cref="Status"/> set to <see cref="ParseStepStatus.Error"/>.</returns>
    public static ParseStep<TVal> Err(PipelineError error) => new(ParseStepStatus.Error, default!, error);

    /// <summary>
    /// Creates a failed <see cref="ParseStep{TVal}"/> by constructing a new <see cref="PipelineError"/>.
    /// </summary>
    /// <param name="code">The machine-readable <see cref="PipelineErrorCode"/> classifying the failure.</param>
    /// <param name="message">A human-readable diagnostic message describing the failure.</param>
    /// <param name="lineNumber">The 1-based JSONL line number where the failure occurred, or <c>0</c> if not line-scoped.</param>
    /// <returns>A <see cref="ParseStep{TVal}"/> with <see cref="Status"/> set to <see cref="ParseStepStatus.Error"/>.</returns>
    public static ParseStep<TVal> Err(PipelineErrorCode code, string message, long lineNumber = 0)
        => Err(new PipelineError(code, message, lineNumber));
}
