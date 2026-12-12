using WSAS.Common.Errors;
using WSAS.Common.Primitives;

namespace WSAS.Core.Internal.Normalization;

internal interface IStationNameNormalizer
{
    Result<AggregationError, Unit> ValidateByteLength(ReadOnlySpan<byte> utf8Name, long lineNumber = 0);

    Result<AggregationError, int> TryFoldToUtf8(ReadOnlySpan<byte> utf8Name, Span<byte> destination, long lineNumber = 0);

    ulong ComputeHash(ReadOnlySpan<byte> foldedUtf8, ulong seed);

    Result<AggregationError, string> TryToCamelCase(ReadOnlySpan<byte> utf8Name, long lineNumber = 0);
}
