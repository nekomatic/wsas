using WSAS.Common.Errors;
using WSAS.Core.Errors;
using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Tests.Core.Errors;

[TestClass]
public sealed class CoreErrorMapperTests
{
    [TestMethod(DisplayName = "Maps every client-actionable PipelineErrorCode to its expected public AggregationErrorCode preserving line number.")]
    public void ToPublicError_ClientPipelineErrors_MapsCodeAndPreservesMessageAndLine()
    {
        (PipelineErrorCode InternalCode, AggregationErrorCode ExpectedPublicCode)[] cases =
        [
            (PipelineErrorCode.MalformedJson, AggregationErrorCode.MalformedJson),
            (PipelineErrorCode.InvalidStationName, AggregationErrorCode.InvalidStationName),
            (PipelineErrorCode.InvalidTemperature, AggregationErrorCode.InvalidTemperature),
            (PipelineErrorCode.LineTooLong, AggregationErrorCode.LineTooLong),
            (PipelineErrorCode.RecordLimitExceeded, AggregationErrorCode.RecordLimitExceeded),
            (PipelineErrorCode.StationLimitExceeded, AggregationErrorCode.StationCapacityExceeded),
            (PipelineErrorCode.Canceled, AggregationErrorCode.Canceled)
        ];

        foreach ((PipelineErrorCode internalCode, AggregationErrorCode expectedPublicCode) in cases)
        {
            var internalError = new PipelineError(internalCode, "Safe client message.", LineNumber: 17);

            AggregationError publicError = CoreErrorMapper.ToPublicError(internalError);

            Assert.AreEqual(expectedPublicCode, publicError.Code);
            Assert.AreEqual("Safe client message.", publicError.Message);
            Assert.AreEqual(17L, publicError.LineNumber);
        }
    }

    [TestMethod(DisplayName = "Sanitizes internal-only PipelineError codes into UnexpectedFailure without leaking diagnostic details.")]
    public void ToPublicError_InternalOnlyPipelineErrors_CollapsesToSanitizedUnexpectedFailure()
    {
        (PipelineErrorCode InternalCode, string ExpectedSanitizedMessage)[] cases =
        [
            (PipelineErrorCode.StreamReadFailed, CoreErrorMapper.SanitizedStreamReadFailedMessage),
            (PipelineErrorCode.InternalInvariantViolation, CoreErrorMapper.SanitizedInternalInvariantMessage),
            (PipelineErrorCode.None, CoreErrorMapper.SanitizedUnexpectedFailureMessage)
        ];

        foreach ((PipelineErrorCode internalCode, string expectedSanitizedMessage) in cases)
        {
            var internalError = new PipelineError(internalCode, "SENSITIVE_INTERNAL_DETAIL_12345", LineNumber: 5);

            AggregationError publicError = CoreErrorMapper.ToPublicError(internalError);

            Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, publicError.Code);
            Assert.AreEqual(expectedSanitizedMessage, publicError.Message);
            Assert.IsFalse(publicError.Message.Contains("SENSITIVE_INTERNAL_DETAIL_12345", StringComparison.Ordinal));
            Assert.AreEqual(5L, publicError.LineNumber);
        }
    }

    [TestMethod(DisplayName = "Maps session admission, lifecycle, and unexpected CoreSessionErrorCode values with proper grouping and sanitization.")]
    public void ToPublicError_CoreSessionErrors_MapsAndSanitizesProperly()
    {
        AggregationError invalidCorr = CoreErrorMapper.ToPublicError(
            new CoreSessionError(CoreSessionErrorCode.InvalidCorrelationId, "Invalid correlation ID."));
        Assert.AreEqual(AggregationErrorCode.InvalidCorrelationId, invalidCorr.Code);

        AggregationError dupCorr = CoreErrorMapper.ToPublicError(
            new CoreSessionError(CoreSessionErrorCode.DuplicateCorrelationId, "Duplicate correlation ID."));
        Assert.AreEqual(AggregationErrorCode.DuplicateCorrelationId, dupCorr.Code);

        AggregationError limitErr = CoreErrorMapper.ToPublicError(
            new CoreSessionError(CoreSessionErrorCode.ActiveSessionLimitExceeded, "Active count 1024 reached limit 1024."));
        Assert.AreEqual(AggregationErrorCode.ActiveSessionLimitExceeded, limitErr.Code);
        Assert.AreEqual(CoreErrorMapper.SanitizedActiveSessionLimitMessage, limitErr.Message);
        Assert.IsFalse(limitErr.Message.Contains("1024", StringComparison.Ordinal));

        foreach (CoreSessionErrorCode lifecycleCode in new[]
        {
            CoreSessionErrorCode.InvalidSessionTransition,
            CoreSessionErrorCode.ConcurrentSessionAccess,
            CoreSessionErrorCode.SessionDisposed,
            CoreSessionErrorCode.InvalidArgument
        })
        {
            AggregationError mapped = CoreErrorMapper.ToPublicError(new CoreSessionError(lifecycleCode, "Lifecycle error."));
            Assert.AreEqual(AggregationErrorCode.InvalidState, mapped.Code);
        }

        AggregationError invalidConfig = CoreErrorMapper.ToPublicError(
            new CoreSessionError(CoreSessionErrorCode.InvalidConfiguration, "MaxLineBytes is out of range."));
        Assert.AreEqual(AggregationErrorCode.InvalidConfiguration, invalidConfig.Code);
        Assert.AreEqual("MaxLineBytes is out of range.", invalidConfig.Message);

        AggregationError unexpected = CoreErrorMapper.ToPublicError(
            new CoreSessionError(CoreSessionErrorCode.UnexpectedException, "RAW_STACK_TRACE_LEAK"));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, unexpected.Code);
        Assert.AreEqual(CoreErrorMapper.SanitizedUnexpectedFailureMessage, unexpected.Message);
        Assert.IsFalse(unexpected.Message.Contains("RAW_STACK_TRACE_LEAK", StringComparison.Ordinal));
    }
}
