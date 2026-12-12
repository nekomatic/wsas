using WSAS.Common.Primitives;

namespace WSAS.Tests;

internal static class ResultAssertions
{
    public static TVal RequireOk<TErr, TVal>(Result<TErr, TVal> result, string? message = null)
        where TErr : notnull
        where TVal : notnull
    {
        Assert.IsTrue(result.TryGetValue(out TVal? value), message);
        Assert.IsNotNull(value, message);
        return value;
    }
}
