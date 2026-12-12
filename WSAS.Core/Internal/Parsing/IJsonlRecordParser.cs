using WSAS.Common.Errors;
using WSAS.Common.Primitives;

namespace WSAS.Core.Internal.Parsing;

internal interface IJsonlRecordParser
{
    Result<AggregationError, Unit> TryParseLine(
        ReadOnlySpan<byte> utf8Line,
        Span<byte> unescapeScratch,
        long lineNumber,
        out ReadOnlySpan<byte> utf8StationName,
        out short temperatureTenths);
}
