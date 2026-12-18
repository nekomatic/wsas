namespace WSAS.Core.Errors;

/// <summary>
/// Internal core error codes covering factory admission, session lifecycle, and unexpected boundary faults.
/// Never exposed directly outside <c>WSAS.Core</c>; mapped and sanitized via <see cref="CoreErrorMapper"/>.
/// </summary>
internal enum CoreSessionErrorCode
{
    None = 0,
    InvalidCorrelationId = 1,
    DuplicateCorrelationId = 2,
    ActiveSessionLimitExceeded = 3,
    InvalidSessionTransition = 4,
    ConcurrentSessionAccess = 5,
    SessionDisposed = 6,
    InvalidArgument = 7,
    Canceled = 8,
    UnexpectedException = 9,
    InvalidConfiguration = 10
}
