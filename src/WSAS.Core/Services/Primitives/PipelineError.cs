namespace WSAS.Core.Services.Primitives;

internal readonly record struct PipelineError(
    PipelineErrorCode Code,
    string Message,
    long LineNumber = 0)
{
    public bool HasLineNumber => LineNumber > 0;
}
