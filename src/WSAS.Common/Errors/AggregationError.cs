using System.Runtime.InteropServices.JavaScript;
using WSAS.Common.Primitives;

namespace WSAS.Common.Errors;

/// <summary>
/// Value-type error payload. LineNumber == 0 indicates a session-level error not tied to a specific line.
/// </summary>
public readonly record struct AggregationError(
    AggregationErrorCode Code,
    string Message,
    long LineNumber = 0)
{
    public bool HasLineNumber => LineNumber > 0;
}

public readonly record struct ErrorResult(ErrorCode ErrorCode, string Message) { }


