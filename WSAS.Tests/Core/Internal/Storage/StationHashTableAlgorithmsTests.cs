using System.Text;
using WSAS.Core.Internal.Math;
using WSAS.Core.Internal.Storage;

namespace WSAS.Tests.Core.Internal.Storage;

[TestClass]
public sealed class StationHashTableAlgorithmsTests
{
    [TestMethod(DisplayName = "ComputeInitialBucketCount returns powers of two maintaining at most 50 percent starting load.")]
    [DataRow(1, 4)]
    [DataRow(2, 4)]
    [DataRow(3, 8)]
    [DataRow(4, 8)]
    [DataRow(5, 16)]
    [DataRow(1024, 2048)]
    public void ComputeInitialBucketCount_ReturnsExpectedPowerOfTwo(int initialCapacity, int expectedBuckets)
    {
        int actual = StationHashTableAlgorithms.ComputeInitialBucketCount(initialCapacity);

        Assert.AreEqual(expectedBuckets, actual);
        Assert.IsTrue(int.IsPow2(actual));
    }

    [TestMethod(DisplayName = "ShouldGrowBuckets triggers strictly when nextSlotCount exceeds half of bucketCount.")]
    public void ShouldGrowBuckets_EnforcesHalfLoadThreshold()
    {
        Assert.IsFalse(StationHashTableAlgorithms.ShouldGrowBuckets(4, 8));
        Assert.IsTrue(StationHashTableAlgorithms.ShouldGrowBuckets(5, 8));
    }

    [TestMethod(DisplayName = "FindSlotIndex wraps around bucketMask and resolves equal hashes by key bytes.")]
    public void FindSlotIndex_HandlesWrapAroundAndCollisions()
    {
        // 8 buckets -> mask 7. Both keys hash to bucket 7; slot 0 occupies 7, slot 1 wraps to 0.
        byte[] arena = Encoding.UTF8.GetBytes("alphaalphabeta");
        StationSlot[] slots =
        [
            new(0x1007UL, 0, 5, StationStats.Create(10)),  // "alpha"
            new(0x1007UL, 5, 9, StationStats.Create(20))   // "alphabeta"
        ];
        int[] buckets = new int[8];
        buckets[7] = 1; // slot 0 + 1
        buckets[0] = 2; // slot 1 + 1 (wrapped)

        int matchFirst = StationHashTableAlgorithms.FindSlotIndex(buckets, slots, arena, 7, 0x1007UL, "alpha"u8);
        int matchSecond = StationHashTableAlgorithms.FindSlotIndex(buckets, slots, arena, 7, 0x1007UL, "alphabeta"u8);
        int missNextEmpty = StationHashTableAlgorithms.FindSlotIndex(buckets, slots, arena, 7, 0x1007UL, "gamma"u8);
        int missDiffHashSameBucket = StationHashTableAlgorithms.FindSlotIndex(buckets, slots, arena, 7, 0x2007UL, "alpha"u8);

        Assert.AreEqual(0, matchFirst);
        Assert.AreEqual(1, matchSecond);
        Assert.AreEqual(~1, missNextEmpty);
        Assert.AreEqual(~1, missDiffHashSameBucket);
    }

    [TestMethod(DisplayName = "FindSlotIndex and FindEmptyBucketIndex return sentinel errors when a bucket table has no empty slot.")]
    public void FindMethods_FullTable_ReturnSentinelErrors()
    {
        int[] fullBuckets = [1, 2, 3, 4];
        byte[] arena = "abcd"u8.ToArray();
        StationSlot[] slots =
        [
            new(0UL, 0, 1, StationStats.Create(1)),
            new(1UL, 1, 1, StationStats.Create(2)),
            new(2UL, 2, 1, StationStats.Create(3)),
            new(3UL, 3, 1, StationStats.Create(4))
        ];

        int slotResult = StationHashTableAlgorithms.FindSlotIndex(fullBuckets, slots, arena, 3, 99UL, "z"u8);
        int emptyResult = StationHashTableAlgorithms.FindEmptyBucketIndex(fullBuckets, 3, 99UL);

        Assert.AreEqual(int.MinValue, slotResult);
        Assert.AreEqual(-1, emptyResult);
    }

    [TestMethod(DisplayName = "RehashBuckets clears dirty target buffer entries and reinserts all slots cleanly.")]
    public void RehashBuckets_ClearsDirtyBufferAndPreservesAllSlots()
    {
        byte[] arena = "ab"u8.ToArray();
        StationSlot[] slots =
        [
            new(0x0007UL, 0, 1, StationStats.Create(10)),
            new(0x000FUL, 1, 1, StationStats.Create(20))
        ];

        int[] newBuckets = new int[16];
        Array.Fill(newBuckets, 999);

        StationHashTableAlgorithms.RehashBuckets(slots, 2, newBuckets, 15);

        Assert.AreEqual(1, newBuckets[7]);
        Assert.AreEqual(2, newBuckets[15]);
        Assert.AreEqual(2, newBuckets.Count(v => v != 0));
    }
}
