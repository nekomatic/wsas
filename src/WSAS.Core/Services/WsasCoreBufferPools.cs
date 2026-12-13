using System.Buffers;
using WSAS.Core.Algorithms;
using WSAS.Core.Configuration;
using WSAS.Core.Models;

namespace WSAS.Core.Services;

/// <summary>
/// Private <see cref="ArrayPool{T}"/> instances scoped to a single <c>WSAS.Core</c> factory,
/// isolating session buffers from process-wide <see cref="ArrayPool{T}.Shared"/> callers.
/// </summary>
internal sealed class WsasCoreBufferPools
{
    private const int DefaultMaxArraysPerBucket = 16;

    internal static WsasCoreBufferPools Default { get; } = CreateFor(WsasCoreConfigurationSnapshot.Default);

    private WsasCoreBufferPools(
        ArrayPool<int> buckets,
        ArrayPool<StationSlot> slots,
        ArrayPool<byte> keyArenas,
        ArrayPool<string> names,
        ArrayPool<byte> lineBuffers)
    {
        Buckets = buckets;
        Slots = slots;
        KeyArenas = keyArenas;
        Names = names;
        LineBuffers = lineBuffers;
    }

    internal ArrayPool<int> Buckets { get; }

    internal ArrayPool<StationSlot> Slots { get; }

    internal ArrayPool<byte> KeyArenas { get; }

    internal ArrayPool<string> Names { get; }

    internal ArrayPool<byte> LineBuffers { get; }

    internal static WsasCoreBufferPools CreateFor(WsasCoreConfigurationSnapshot snapshot)
    {
        int maxBuckets = StationHashTable.ComputeInitialBucketCount(snapshot.MaxUniqueStations);
        int maxSlots = Math.Max(16, snapshot.MaxUniqueStations);
        int maxKeyArenaBytes = (int)Math.Min(
            int.MaxValue,
            Math.Max(16_384L, (long)snapshot.MaxUniqueStations * StationName.MaxByteLength));
        int maxLineBytes = Math.Max(JsonlFraming.StackCopyThreshold * 2, snapshot.MaxLineBytes);

        return new WsasCoreBufferPools(
            ArrayPool<int>.Create(maxBuckets, DefaultMaxArraysPerBucket),
            ArrayPool<StationSlot>.Create(maxSlots, DefaultMaxArraysPerBucket),
            ArrayPool<byte>.Create(maxKeyArenaBytes, DefaultMaxArraysPerBucket),
            ArrayPool<string>.Create(maxSlots, DefaultMaxArraysPerBucket),
            ArrayPool<byte>.Create(maxLineBytes, DefaultMaxArraysPerBucket));
    }
}
