using System.Runtime.CompilerServices;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Algorithms;
using WSAS.Core.Configuration;
using WSAS.Core.Models;
using WSAS.Core.Services;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Services;

[TestClass]
public sealed class StationAccumulatorTests
{
    [TestMethod(DisplayName = "Folds all baked-in station fixture variants into uniquely named ordinal-sorted results.")]
    public void TryRecord_AllStationFixtures_AggregatesToUniqueSortedStations()
    {
        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 16, maxUniqueStations: 1_000);
        var normalizer = new StationNameNormalizer();

        List<(string Variant, short Temp)> interleaved = [];
        for (int v = 0; v < 6; v++)
        {
            for (int g = 0; g < StationFixtures.AllGroups.Length; g++)
            {
                short temp = (short)((g - 50) * 10 + v);
                interleaved.Add((StationFixtures.AllGroups[g].Variants[v], temp));
            }
        }

        List<(string Variant, short Temp)> reversed = interleaved.AsEnumerable().Reverse().ToList();

        foreach (List<(string Variant, short Temp)> sequence in new[] { interleaved, reversed })
        {
            using var accumulator = new StationAccumulator(normalizer, options);
            long line = 0;
            foreach ((string variant, short temp) in sequence)
            {
                line++;
                Result<AggregationError, Unit> res = accumulator.TryRecord(Encoding.UTF8.GetBytes(variant), temp, line);
                Assert.IsTrue(res.TryGetValue(out _));
            }

            Assert.AreEqual(StationFixtures.AllGroups.Length, accumulator.Count);
            StationAggregateEntry[] entries = ResultAssertions.RequireOk(accumulator.BuildSortedResults());
            Assert.HasCount(StationFixtures.AllGroups.Length, entries);

            var uniqueNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entries.Length; i++)
            {
                Assert.IsTrue(uniqueNames.Add(entries[i].StationName));
                if (i > 0)
                {
                    Assert.IsGreaterThan(0, StringComparer.Ordinal.Compare(entries[i].StationName, entries[i - 1].StationName));
                }
            }
        }
    }

    [TestMethod(DisplayName = "Keeps every distinct station separate under total 64-bit hash collision.")]
    public void TryRecord_Constant64BitHashCollision_KeepsEveryStationDistinct()
    {
        var collisionNormalizer = new CustomHashNormalizer((_, _) => 0xDEAD_BEEF_CAFE_BABEUL);
        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 8, maxUniqueStations: 128);
        string[] distinctStations =
        [
            "ab", "ba", "ac", "a", "aa", "aaa", " ", "  ", "   ", "s1",
            "s2", "s3", "s4", "s5", "s6", "s7", "s8", "s9", "s10", "s11"
        ];

        using var accumulator = new StationAccumulator(collisionNormalizer, options);
        for (int i = 0; i < distinctStations.Length; i++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(distinctStations[i]);
            short firstTemp = (short)(i * 10);
            short secondTemp = (short)(i * 10 + 2);
            Assert.IsTrue(accumulator.TryRecord(utf8, firstTemp).TryGetValue(out _));
            Assert.IsTrue(accumulator.TryRecord(utf8, secondTemp).TryGetValue(out _));
        }

        Assert.AreEqual(distinctStations.Length, accumulator.Count);
        StationAggregateEntry[] entries = ResultAssertions.RequireOk(accumulator.BuildSortedResults());
        Assert.HasCount(distinctStations.Length, entries);

        Dictionary<string, StationAggregateEntry> map = entries.ToDictionary(e => e.StationName, StringComparer.Ordinal);
        for (int i = 0; i < distinctStations.Length; i++)
        {
            string expectedName = ResultAssertions.RequireOk(StationName.TryToCamelCase(Encoding.UTF8.GetBytes(distinctStations[i])));
            StationAggregateEntry actual = map[expectedName];
            Assert.AreEqual((short)(i * 10), actual.MinTenths);
            Assert.AreEqual((short)(i * 10 + 1), actual.MeanTenths);
            Assert.AreEqual((short)(i * 10 + 2), actual.MaxTenths);
        }
    }

    [TestMethod(DisplayName = "Resolves bucket-mask wrap-around collisions before and after GrowBuckets rehash.")]
    public void TryRecord_BucketMaskWrapAroundAndRehash_PreservesAllEntries()
    {
        // InitialCapacity = 4 -> 8 buckets (_bucketMask = 7). Assign distinct hashes whose low bits all hit bucket 7.
        var wrapNormalizer = new CustomHashNormalizer((key, _) =>
        {
            int id = int.Parse(Encoding.UTF8.GetString(key));
            return ((ulong)id << 12) | 0x0007UL;
        });

        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 4, maxUniqueStations: 64);
        using var accumulator = new StationAccumulator(wrapNormalizer, options);

        // Insert 1..4 (fits before 50% growth of 8 buckets -> wraps 7 -> 0 -> 1 -> 2), then 5..20 triggers multiple GrowBuckets.
        for (int id = 1; id <= 20; id++)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(id.ToString());
            Assert.IsTrue(accumulator.TryRecord(utf8, (short)id).TryGetValue(out _));
            Assert.IsTrue(accumulator.TryRecord(utf8, (short)(id + 2)).TryGetValue(out _));
        }

        Assert.AreEqual(20, accumulator.Count);
        StationAggregateEntry[] entries = ResultAssertions.RequireOk(accumulator.BuildSortedResults());
        Assert.HasCount(20, entries);
        foreach (StationAggregateEntry entry in entries)
        {
            int id = int.Parse(entry.StationName);
            Assert.AreEqual((short)id, entry.MinTenths);
            Assert.AreEqual((short)(id + 1), entry.MeanTenths);
            Assert.AreEqual((short)(id + 2), entry.MaxTenths);
        }
    }

    [TestMethod(DisplayName = "Maintains exact stats and uniqueness across repeated slot, bucket, and arena resizes from InitialCapacity 1.")]
    public void TryRecord_MultipleResizesFromCapacityOne_MatchesReferenceDictionary()
    {
        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 1, maxUniqueStations: 2_000);
        using var accumulator = new StationAccumulator(new StationNameNormalizer(), options);
        var expected = new Dictionary<string, StationStats>(StringComparer.Ordinal);

        const int uniqueCount = 1_000;
        for (int i = 0; i < uniqueCount; i++)
        {
            string lower = $"station-alpha-long-prefix-{i:D4}";
            string upper = lower.ToUpperInvariant();
            short t1 = (short)((i % 199) - 99);
            short t2 = (short)(((i * 3) % 199) - 99);

            Assert.IsTrue(accumulator.TryRecord(Encoding.UTF8.GetBytes(lower), t1).TryGetValue(out _));
            Assert.IsTrue(accumulator.TryRecord(Encoding.UTF8.GetBytes(upper), t2).TryGetValue(out _));

            string camel = ResultAssertions.RequireOk(StationName.TryToCamelCase(Encoding.UTF8.GetBytes(lower)));
            StationStats stats = StationStats.Create(t1);
            stats.Record(t2);
            expected[camel] = stats;

            Assert.AreEqual(i + 1, accumulator.Count);
        }

        StationAggregateEntry[] entries = ResultAssertions.RequireOk(accumulator.BuildSortedResults());
        Assert.HasCount(uniqueCount, entries);

        foreach (StationAggregateEntry entry in entries)
        {
            StationStats refStats = expected[entry.StationName];
            Assert.IsTrue(refStats.TryComputeMeanTenths(options.RoundingMode, out short expectedMean));
            Assert.AreEqual(refStats.MinTenths, entry.MinTenths);
            Assert.AreEqual(expectedMean, entry.MeanTenths);
            Assert.AreEqual(refStats.MaxTenths, entry.MaxTenths);
        }
    }

    [TestMethod(DisplayName = "Enforces MaxUniqueStations on new stations while accepting additional measurements for existing stations.")]
    public void TryRecord_AtMaxUniqueStations_RejectsNewAndAcceptsExisting()
    {
        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 2, maxUniqueStations: 3);
        using var accumulator = new StationAccumulator(new StationNameNormalizer(), options);

        Assert.IsTrue(accumulator.TryRecord("A"u8, 10, 1).TryGetValue(out _));
        Assert.IsTrue(accumulator.TryRecord("B"u8, 20, 2).TryGetValue(out _));
        Assert.IsTrue(accumulator.TryRecord("C"u8, 30, 3).TryGetValue(out _));
        Assert.AreEqual(3, accumulator.Count);

        // Existing station still succeeds at full capacity.
        Assert.IsTrue(accumulator.TryRecord("b"u8, 40, 4).TryGetValue(out _));
        Assert.AreEqual(3, accumulator.Count);

        // New unique station N+1 fails with StationCapacityExceeded and exact line number.
        Assert.IsTrue(accumulator.TryRecord("D"u8, 50, 5).TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, err.Code);
        Assert.AreEqual(5L, err.LineNumber);
        Assert.AreEqual(3, accumulator.Count);
    }

    [TestMethod(DisplayName = "Combines overlapping and disjoint stations across distinct seeds while enforcing capacity and state guards.")]
    public void TryMergeFrom_CombinesAcrossSeedsAndEnforcesGuards()
    {
        var options = new WsasCoreConfigurationSnapshot(initialCapacity: 2, maxUniqueStations: 4);
        var normalizer = new StationNameNormalizer();
        using var target = new StationAccumulator(normalizer, options);
        using var source = new StationAccumulator(normalizer, options);

        Assert.IsTrue(target.TryRecord("Hamburg"u8, 100).TryGetValue(out _));
        Assert.IsTrue(target.TryRecord("Berlin"u8, 200).TryGetValue(out _));

        Assert.IsTrue(source.TryRecord("hamburg"u8, 300).TryGetValue(out _));
        Assert.IsTrue(source.TryRecord("Łódź"u8, -50).TryGetValue(out _));

        // Self-merge fails cleanly.
        Assert.IsTrue(target.TryMergeFrom(target).TryGetError(out AggregationError selfErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, selfErr.Code);

        // Valid cross-seed merge combines Hamburg and adds Łódź.
        Assert.IsTrue(target.TryMergeFrom(source).TryGetValue(out _));
        Assert.AreEqual(3, target.Count);
        StationAggregateEntry[] merged = ResultAssertions.RequireOk(target.BuildSortedResults());
        Dictionary<string, StationAggregateEntry> map = merged.ToDictionary(e => e.StationName, StringComparer.Ordinal);
        Assert.AreEqual((short)100, map["Hamburg"].MinTenths);
        Assert.AreEqual((short)200, map["Hamburg"].MeanTenths);
        Assert.AreEqual((short)300, map["Hamburg"].MaxTenths);
        Assert.AreEqual((short)-50, map["Łódź"].MeanTenths);

        // Capacity overflow during merge returns StationCapacityExceeded.
        using var overflowSource = new StationAccumulator(normalizer, options);
        Assert.IsTrue(overflowSource.TryRecord("Tokyo"u8, 10).TryGetValue(out _));
        Assert.IsTrue(overflowSource.TryRecord("Oslo"u8, 20).TryGetValue(out _));
        Assert.IsTrue(target.TryMergeFrom(overflowSource).TryGetError(out AggregationError capErr));
        Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, capErr.Code);

        // Disposed source/target returns InvalidState while keeping using leak-safety.
        // ReSharper disable once DisposeOnUsingVariable
        source.Dispose();
        Assert.IsTrue(target.TryMergeFrom(source).TryGetError(out AggregationError srcDisposedErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, srcDisposedErr.Code);
        Assert.IsTrue(target.TryMergeFrom(new FailingBuildAccumulator(default)).TryGetError(out AggregationError compatErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, compatErr.Code);
    }

    [TestMethod(DisplayName = "Leaves Count unchanged on invalid temperature or station name and returns empty results when empty.")]
    public void TryRecord_ValidationFailuresAndEmptyAccumulator_BehaveSafely()
    {
        using var accumulator = new StationAccumulator(new StationNameNormalizer(), WsasCoreConfigurationSnapshot.Default);

        StationAggregateEntry[] emptyResults = ResultAssertions.RequireOk(accumulator.BuildSortedResults());
        Assert.IsEmpty(emptyResults);

        Assert.IsTrue(accumulator.TryRecord("Hamburg"u8, 1000, 1).TryGetError(out AggregationError tempErr));
        Assert.AreEqual(AggregationErrorCode.ParserInvalidTemperature, tempErr.Code);
        Assert.AreEqual(0, accumulator.Count);

        Assert.IsTrue(accumulator.TryRecord([], 100, 2).TryGetError(out AggregationError nameErr));
        Assert.AreEqual(AggregationErrorCode.ParserInvalidStationName, nameErr.Code);
        Assert.AreEqual(0, accumulator.Count);
    }

    [TestMethod(DisplayName = "Releases resources idempotently on Dispose and rejects subsequent calls with InvalidState.")]
    public void Dispose_IsIdempotentAndTransitionsToInvalidState()
    {
        var accumulator = new StationAccumulator(new StationNameNormalizer(), WsasCoreConfigurationSnapshot.Default);
        using var other = new StationAccumulator(new StationNameNormalizer(), WsasCoreConfigurationSnapshot.Default);
        Assert.IsTrue(accumulator.TryRecord("Hamburg"u8, 10).TryGetValue(out _));

        accumulator.Dispose();
        accumulator.Dispose();

        Assert.IsTrue(accumulator.IsDisposed);
        Assert.AreEqual(0, accumulator.Count);
        Assert.IsTrue(accumulator.TryRecord("Berlin"u8, 10).TryGetError(out AggregationError recErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, recErr.Code);
        Assert.IsTrue(accumulator.TryMergeFrom(other).TryGetError(out AggregationError mergeErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, mergeErr.Code);
        Assert.IsTrue(accumulator.BuildSortedResults().TryGetError(out AggregationError buildErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, buildErr.Code);
    }

    [TestMethod(DisplayName = "Performs zero heap allocations in steady state across 20,000 ASCII and UTF-8 measurements.")]
    public void TryRecord_SteadyStateExistingStations_AllocatesZeroManagedBytes()
    {
        using var accumulator = new StationAccumulator(new StationNameNormalizer(), new WsasCoreConfigurationSnapshot(initialCapacity: 16));
        byte[][] stations =
        [
            "Hamburg"u8.ToArray(),
            "ST. JOHN'S"u8.ToArray(),
            Encoding.UTF8.GetBytes("Zürich"),
            Encoding.UTF8.GetBytes("東京 Station"),
            Encoding.UTF8.GetBytes("Київ")
        ];

        // Warm up unique stations, Tiered Compilation, and Dynamic PGO past Tier 0 before measuring.
        foreach (byte[] station in stations)
        {
            Assert.IsTrue(accumulator.TryRecord(station, 120).TryGetValue(out _));
        }

        ExecuteSteadyStateBatch(accumulator, stations, 500);

        long before = GC.GetAllocatedBytesForCurrentThread();
        ExecuteSteadyStateBatch(accumulator, stations, 20_000);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.AreEqual(0L, after - before);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ExecuteSteadyStateBatch(StationAccumulator accumulator, byte[][] stations, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            byte[] station = stations[i % stations.Length];
            short tenths = (short)((i % 199) - 99);
            Result<AggregationError, Unit> res = accumulator.TryRecord(station, tenths);
            if (!res.TryGetValue(out _))
            {
                Assert.Fail("Expected steady-state TryRecord to succeed.");
            }
        }
    }
}
