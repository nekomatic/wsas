using System.Numerics;
using System.Runtime.CompilerServices;
using WSAS.Core.Models;

namespace WSAS.Core.Algorithms;

internal static class StationHashTableAlgorithms
{
    private const int MaxBucketCount = 1 << 30;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ComputeInitialBucketCount(int initialCapacity)
    {
        // Round 2x initial capacity up to a power of 2 for <= 50% starting load.
        ulong minBuckets = (ulong)System.Math.Max(2, initialCapacity) * 2UL;
        ulong rounded = BitOperations.RoundUpToPowerOf2(minBuckets);
        return (int)System.Math.Min(rounded, (ulong)MaxBucketCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool ShouldGrowBuckets(int nextSlotCount, int bucketCount)
        => (long)nextSlotCount * 2L > bucketCount;

    public static int FindSlotIndex(
        ReadOnlySpan<int> buckets,
        ReadOnlySpan<StationSlot> slots,
        ReadOnlySpan<byte> keyArena,
        int bucketMask,
        ulong hash,
        ReadOnlySpan<byte> foldedKey)
    {
        // Open-addressing probe loop using 1-based slot indexes (0 = empty bucket).
        // Returns >= 0 on match, ~emptyBucketIndex (< 0) on miss, or int.MinValue if no empty bucket exists.
        int startBucket = (int)hash & bucketMask;
        int bucketIndex = startBucket;

        do
        {
            int slotIndexPlusOne = buckets[bucketIndex];
            if (slotIndexPlusOne == 0)
            {
                return ~bucketIndex;
            }

            // Collision detection: verify full hash, key length, and exact folded bytes.
            int slotIndex = slotIndexPlusOne - 1;
            ref readonly StationSlot slot = ref slots[slotIndex];
            if (slot.Hash == hash &&
                slot.KeyLength == foldedKey.Length &&
                keyArena.Slice(slot.KeyOffset, slot.KeyLength).SequenceEqual(foldedKey))
            {
                return slotIndex;
            }

            // Hash collision or key mismatch: probe next bucket with wrap-around.
            bucketIndex = (bucketIndex + 1) & bucketMask;
        } while (bucketIndex != startBucket);

        return int.MinValue;
    }

    public static int FindEmptyBucketIndex(
        ReadOnlySpan<int> buckets,
        int bucketMask,
        ulong hash)
    {
        int startBucket = (int)hash & bucketMask;
        int bucketIndex = startBucket;

        do
        {
            if (buckets[bucketIndex] == 0)
            {
                return bucketIndex;
            }

            bucketIndex = (bucketIndex + 1) & bucketMask;
        } while (bucketIndex != startBucket);

        return -1;
    }

    public static void RehashBuckets(
        ReadOnlySpan<StationSlot> slots,
        int count,
        Span<int> newBuckets,
        int newMask)
    {
        newBuckets.Clear();

        for (int i = 0; i < count; i++)
        {
            int bucketIndex = FindEmptyBucketIndex(newBuckets, newMask, slots[i].Hash);
            newBuckets[bucketIndex] = i + 1;
        }
    }
}
