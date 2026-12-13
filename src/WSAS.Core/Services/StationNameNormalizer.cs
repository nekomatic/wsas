using System.Runtime.CompilerServices;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationNameNormalizer : IStationNameNormalizer
{
    internal const int MinByteLength = StationName.MinByteLength;
    internal const int MaxByteLength = StationName.MaxByteLength;
    internal const int MaxFoldedByteBufferSize = StationName.MaxFoldedByteBufferSize;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, Unit> ValidateByteLength(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationName.ValidateByteLength(utf8Name, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, int> TryFoldToUtf8(ReadOnlySpan<byte> utf8Name, Span<byte> destination, long lineNumber = 0)
        => StationName.TryFoldToUtf8(utf8Name, destination, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ComputeHash(ReadOnlySpan<byte> foldedUtf8, ulong seed)
        => StationName.ComputeHash(foldedUtf8, seed);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, string> TryToCamelCase(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationName.TryToCamelCase(utf8Name, lineNumber);
}
