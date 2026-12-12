using System.Runtime.CompilerServices;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Services.Abstractions;

namespace WSAS.Core.Services;

internal sealed class StationNameNormalizer : IStationNameNormalizer
{
    public const int MinByteLength = StationNameAlgorithms.MinByteLength;
    public const int MaxByteLength = StationNameAlgorithms.MaxByteLength;
    public const int MaxFoldedByteBufferSize = StationNameAlgorithms.MaxFoldedByteBufferSize;

    internal StationNameNormalizer()
    {
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, Unit> ValidateByteLength(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationNameAlgorithms.ValidateByteLength(utf8Name, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, int> TryFoldToUtf8(ReadOnlySpan<byte> utf8Name, Span<byte> destination, long lineNumber = 0)
        => StationNameAlgorithms.TryFoldToUtf8(utf8Name, destination, lineNumber);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ComputeHash(ReadOnlySpan<byte> foldedUtf8, ulong seed)
        => StationNameAlgorithms.ComputeHash(foldedUtf8, seed);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Result<AggregationError, string> TryToCamelCase(ReadOnlySpan<byte> utf8Name, long lineNumber = 0)
        => StationNameAlgorithms.TryToCamelCase(utf8Name, lineNumber);
}
