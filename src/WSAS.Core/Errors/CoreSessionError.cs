namespace WSAS.Core.Errors;

internal readonly record struct CoreSessionError(
    CoreSessionErrorCode Code,
    string Message,
    long LineNumber = 0)
{
    public bool HasLineNumber => LineNumber > 0;
}
