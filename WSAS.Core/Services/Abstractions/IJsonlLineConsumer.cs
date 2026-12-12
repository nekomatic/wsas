using WSAS.Common.Errors;

namespace WSAS.Core.Services.Abstractions;

internal interface IJsonlLineConsumer
{
    bool TryConsumeLine(
        ReadOnlySpan<byte> lineSpan,
        Span<byte> unescapeScratch,
        long physicalLineNumber,
        out AggregationError error);
}
