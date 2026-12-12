using WSAS.Core.Internal.Math;

namespace WSAS.Tests.Core.Internal.Math;

[TestClass]
public sealed class StationStatsTests
{
    [TestMethod(DisplayName = "Create and TryComputeMeanTenths return identical Min, Mean, and Max for single-measurement boundaries.")]
    [DataRow((short)-999)]
    [DataRow((short)-1)]
    [DataRow((short)0)]
    [DataRow((short)1)]
    [DataRow((short)999)]
    public void SingleMeasurement_MinMeanMaxMatch(short tenths)
    {
        StationStats stats = StationStats.Create(tenths);

        Assert.AreEqual(1L, stats.Count);
        Assert.AreEqual(tenths, stats.SumTenths);
        Assert.AreEqual(tenths, stats.MinTenths);
        Assert.AreEqual(tenths, stats.MaxTenths);
        Assert.IsTrue(stats.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short mean));
        Assert.AreEqual(tenths, mean);
    }

    [TestMethod(DisplayName = "All-negative and all-positive measurement series preserve true MaxTenths and MinTenths without zero bias.")]
    public void UniformSignSeries_PreservesTrueMinAndMax()
    {
        StationStats neg = StationStats.Create(-500);
        neg.Record(-100);

        Assert.AreEqual((short)-500, neg.MinTenths);
        Assert.AreEqual((short)-100, neg.MaxTenths);
        Assert.IsTrue(neg.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short negMean));
        Assert.AreEqual((short)-300, negMean);

        StationStats pos = StationStats.Create(100);
        pos.Record(500);

        Assert.AreEqual((short)100, pos.MinTenths);
        Assert.AreEqual((short)500, pos.MaxTenths);
        Assert.IsTrue(pos.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short posMean));
        Assert.AreEqual((short)300, posMean);
    }

    [TestMethod(DisplayName = "Symmetric extreme values cancel to unsigned zero mean.")]
    public void ExactCancellation_YieldsZeroMean()
    {
        StationStats stats = StationStats.Create(-999);
        stats.Record(999);

        Assert.AreEqual(0L, stats.SumTenths);
        Assert.IsTrue(stats.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short meanAway));
        Assert.IsTrue(stats.TryComputeMeanTenths(MidpointRounding.ToEven, out short meanEven));
        Assert.AreEqual((short)0, meanAway);
        Assert.AreEqual((short)0, meanEven);
    }

    [TestMethod(DisplayName = "TryComputeMeanTenths matches AwayFromZero and ToEven across positive/negative midpoints and neighbors.")]
    [DataRow(1L, 2L, MidpointRounding.AwayFromZero, (short)1)]
    [DataRow(1L, 2L, MidpointRounding.ToEven, (short)0)]
    [DataRow(-1L, 2L, MidpointRounding.AwayFromZero, (short)-1)]
    [DataRow(-1L, 2L, MidpointRounding.ToEven, (short)0)]
    [DataRow(3L, 2L, MidpointRounding.AwayFromZero, (short)2)]
    [DataRow(3L, 2L, MidpointRounding.ToEven, (short)2)]
    [DataRow(-3L, 2L, MidpointRounding.AwayFromZero, (short)-2)]
    [DataRow(-3L, 2L, MidpointRounding.ToEven, (short)-2)]
    [DataRow(499L, 1000L, MidpointRounding.AwayFromZero, (short)0)]
    [DataRow(499L, 1000L, MidpointRounding.ToEven, (short)0)]
    [DataRow(501L, 1000L, MidpointRounding.AwayFromZero, (short)1)]
    [DataRow(501L, 1000L, MidpointRounding.ToEven, (short)1)]
    [DataRow(-499L, 1000L, MidpointRounding.AwayFromZero, (short)0)]
    [DataRow(-499L, 1000L, MidpointRounding.ToEven, (short)0)]
    [DataRow(-501L, 1000L, MidpointRounding.AwayFromZero, (short)-1)]
    [DataRow(-501L, 1000L, MidpointRounding.ToEven, (short)-1)]
    public void TryComputeMeanTenths_FourQuadrantRounding_MatchesMode(
        long sumTenths,
        long count,
        MidpointRounding roundingMode,
        short expectedMean)
    {
        var stats = new StationStats
        {
            SumTenths = sumTenths,
            Count = count,
            MinTenths = -999,
            MaxTenths = 999
        };

        Assert.IsTrue(stats.TryComputeMeanTenths(roundingMode, out short actualMean));
        Assert.AreEqual(expectedMean, actualMean);
    }

    [TestMethod(DisplayName = "TryComputeMeanTenths avoids overflow and floating-point drift at one-billion-row scale.")]
    public void BillionRowScale_ExactWithoutOverflowOrDrift()
    {
        const long billion = 1_000_000_000L;

        var maxPos = new StationStats { SumTenths = 999L * billion, Count = billion, MinTenths = 999, MaxTenths = 999 };
        var maxNeg = new StationStats { SumTenths = -999L * billion, Count = billion, MinTenths = -999, MaxTenths = -999 };
        var belowMid = new StationStats { SumTenths = 499_999_999L, Count = billion, MinTenths = 0, MaxTenths = 1 };
        var exactMidEven = new StationStats { SumTenths = 500_000_000L, Count = billion, MinTenths = 0, MaxTenths = 1 };

        Assert.IsTrue(maxPos.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short posMean));
        Assert.AreEqual((short)999, posMean);
        Assert.IsTrue(maxNeg.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short negMean));
        Assert.AreEqual((short)-999, negMean);
        Assert.IsTrue(belowMid.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short belowMean));
        Assert.AreEqual((short)0, belowMean);
        Assert.IsTrue(exactMidEven.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short midAway));
        Assert.AreEqual((short)1, midAway);
        Assert.IsTrue(exactMidEven.TryComputeMeanTenths(MidpointRounding.ToEven, out short midEven));
        Assert.AreEqual((short)0, midEven);
    }

    [TestMethod(DisplayName = "Merge is commutative, associative, and handles empty source or target safely.")]
    public void Merge_IsCommutativeAssociativeAndEmptySafe()
    {
        StationStats a = StationStats.Create(-120);
        a.Record(30);
        StationStats b = StationStats.Create(450);
        b.Record(10);
        StationStats c = StationStats.Create(-999);

        StationStats ab = a;
        ab.Merge(in b);
        StationStats ba = b;
        ba.Merge(in a);

        Assert.AreEqual(ab.SumTenths, ba.SumTenths);
        Assert.AreEqual(ab.Count, ba.Count);
        Assert.AreEqual(ab.MinTenths, ba.MinTenths);
        Assert.AreEqual(ab.MaxTenths, ba.MaxTenths);

        StationStats abcLeft = ab;
        abcLeft.Merge(in c);
        StationStats bc = b;
        bc.Merge(in c);
        StationStats abcRight = a;
        abcRight.Merge(in bc);

        Assert.AreEqual(abcLeft, abcRight);

        StationStats empty = default;
        StationStats copyA = a;
        copyA.Merge(in empty);
        Assert.AreEqual(a, copyA);

        empty.Merge(in a);
        Assert.AreEqual(a, empty);
    }

    [TestMethod(DisplayName = "TryComputeMeanTenths returns false on non-positive count or unsupported rounding modes.")]
    public void TryComputeMeanTenths_InvalidStateOrMode_ReturnsFalse()
    {
        StationStats zeroCount = default;
        StationStats negativeCount = new() { Count = -1, SumTenths = 10 };
        StationStats validCount = StationStats.Create(15);

        Assert.IsFalse(zeroCount.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short m1));
        Assert.AreEqual((short)0, m1);
        Assert.IsFalse(negativeCount.TryComputeMeanTenths(MidpointRounding.AwayFromZero, out short m2));
        Assert.AreEqual((short)0, m2);
        Assert.IsFalse(validCount.TryComputeMeanTenths(MidpointRounding.ToZero, out short m3));
        Assert.AreEqual((short)0, m3);
        Assert.IsFalse(validCount.TryComputeMeanTenths((MidpointRounding)999, out short m4));
        Assert.AreEqual((short)0, m4);
    }
}
