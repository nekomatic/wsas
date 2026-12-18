using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal static class PipelineResult
{
    public static Result<PipelineError, TVal> Ok<TVal>(TVal value)
        where TVal : notnull
        => Result<PipelineError, TVal>.Ok(value);

    public static Result<PipelineError, Unit> Ok()
        => Result<PipelineError, Unit>.Ok(Unit.Value);

    public static Result<PipelineError, TVal> Err<TVal>(PipelineErrorCode code, string message, long lineNumber = 0)
        where TVal : notnull
        => Result<PipelineError, TVal>.Err(new PipelineError(code, message, lineNumber));

    public static Result<PipelineError, TVal> ToErr<TVal>(this PipelineError error)
        where TVal : notnull
        => Result<PipelineError, TVal>.Err(error);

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

    public static Result<PipelineError, TVal> MalformedJson<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.MalformedJson, message, lineNumber);

    public static Result<PipelineError, TVal> InvalidStationName<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.InvalidStationName, message, lineNumber);

    public static Result<PipelineError, TVal> InvalidTemperature<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.InvalidTemperature, message, lineNumber);

    public static Result<PipelineError, TVal> LineTooLong<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.LineTooLong, message, lineNumber);

    public static Result<PipelineError, TVal> StationLimitExceeded<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.StationLimitExceeded, message, lineNumber);

    public static Result<PipelineError, TVal> RecordLimitExceeded<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.RecordLimitExceeded, message, lineNumber);

    public static Result<PipelineError, TVal> Canceled<TVal>(string message = "Pipeline execution was canceled.", long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.Canceled, message, lineNumber);

    public static Result<PipelineError, TVal> StreamReadFailed<TVal>(string message, long lineNumber = 0)
        where TVal : notnull
        => Err<TVal>(PipelineErrorCode.StreamReadFailed, message, lineNumber);
}
