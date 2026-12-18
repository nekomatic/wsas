using WSAS.Common.Errors;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Core.Errors;

/// <summary>
/// Single sanitization boundary translating internal <see cref="PipelineError"/> and <see cref="CoreSessionError"/>
/// values into public <see cref="AggregationError"/> contracts without leaking internal diagnostics.
/// </summary>
internal static class CoreErrorMapper
{
    internal const string SanitizedActiveSessionLimitMessage = "Maximum active aggregation sessions exceeded.";
    internal const string SanitizedStreamReadFailedMessage = "Failed to read input stream.";
    internal const string SanitizedInternalInvariantMessage = "An internal aggregation error occurred.";
    internal const string SanitizedUnexpectedFailureMessage = "An unexpected aggregation failure occurred.";

    public static AggregationError ToPublicError(in PipelineError error) => error.Code switch
    {
        PipelineErrorCode.MalformedJson => new AggregationError(
            AggregationErrorCode.MalformedJson,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.InvalidStationName => new AggregationError(
            AggregationErrorCode.InvalidStationName,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.InvalidTemperature => new AggregationError(
            AggregationErrorCode.InvalidTemperature,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.LineTooLong => new AggregationError(
            AggregationErrorCode.LineTooLong,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.RecordLimitExceeded => new AggregationError(
            AggregationErrorCode.RecordLimitExceeded,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.StationLimitExceeded => new AggregationError(
            AggregationErrorCode.StationCapacityExceeded,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.Canceled => new AggregationError(
            AggregationErrorCode.Canceled,
            error.Message,
            error.LineNumber),

        PipelineErrorCode.StreamReadFailed => new AggregationError(
            AggregationErrorCode.UnexpectedFailure,
            SanitizedStreamReadFailedMessage,
            error.LineNumber),

        PipelineErrorCode.InternalInvariantViolation => new AggregationError(
            AggregationErrorCode.UnexpectedFailure,
            SanitizedInternalInvariantMessage,
            error.LineNumber),

        _ => new AggregationError(
            AggregationErrorCode.UnexpectedFailure,
            SanitizedUnexpectedFailureMessage,
            error.LineNumber)
    };

    public static AggregationError ToPublicError(in CoreSessionError error) => error.Code switch
    {
        CoreSessionErrorCode.InvalidCorrelationId => new AggregationError(
            AggregationErrorCode.InvalidCorrelationId,
            error.Message),

        CoreSessionErrorCode.DuplicateCorrelationId => new AggregationError(
            AggregationErrorCode.DuplicateCorrelationId,
            error.Message),

        CoreSessionErrorCode.ActiveSessionLimitExceeded => new AggregationError(
            AggregationErrorCode.ActiveSessionLimitExceeded,
            SanitizedActiveSessionLimitMessage),

        CoreSessionErrorCode.InvalidSessionTransition
            or CoreSessionErrorCode.ConcurrentSessionAccess
            or CoreSessionErrorCode.SessionDisposed
            or CoreSessionErrorCode.InvalidArgument => new AggregationError(
                AggregationErrorCode.InvalidState,
                error.Message,
                error.LineNumber),

        CoreSessionErrorCode.InvalidConfiguration => new AggregationError(
            AggregationErrorCode.InvalidConfiguration,
            error.Message),

        CoreSessionErrorCode.Canceled => new AggregationError(
            AggregationErrorCode.Canceled,
            error.Message,
            error.LineNumber),

        _ => new AggregationError(
            AggregationErrorCode.UnexpectedFailure,
            SanitizedUnexpectedFailureMessage,
            error.LineNumber)
    };
}
