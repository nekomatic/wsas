using System.Runtime.CompilerServices;
using WSAS.Common.Models;

namespace WSAS.Core.Services.Storage;

internal struct StationMeasurementState
{
    public short MinTenths;
    public short MaxTenths;
    public long SumTenths;
    public long Count;

    public static StationMeasurementState Create(short initialTenths) => new()
    {
        MinTenths = initialTenths,
        MaxTenths = initialTenths,
        SumTenths = initialTenths,
        Count = 1
    };

    public void Apply(short tenths)
    {
        if (tenths < MinTenths)
        {
            MinTenths = tenths;
        }

        if (tenths > MaxTenths)
        {
            MaxTenths = tenths;
        }

        SumTenths += tenths;
        Count++;
    }

    public readonly StationAggregateResult ToSummary(
        string stationName,
        MidpointRounding roundingMode = MidpointRounding.AwayFromZero)
    {
        long meanTenths = RoundMeanTenths(SumTenths, Count, roundingMode);
        return new StationAggregateResult(
            stationName,
            TenthsToDecimal(MinTenths),
            TenthsToDecimal(meanTenths),
            TenthsToDecimal(MaxTenths));
    }

    // Exact fixed-point midpoint rounding supporting AwayFromZero and ToEven without floating-point drift.
    internal static long RoundMeanTenths(
        long sumTenths,
        long count,
        MidpointRounding roundingMode = MidpointRounding.AwayFromZero)
    {
        if (count <= 0)
        {
            return 0;
        }

        long quotient = sumTenths / count;
        long remainder = sumTenths % count;
        if (remainder == 0)
        {
            return quotient;
        }

        long absRemainderDoubled = Math.Abs(remainder) * 2;
        bool shouldRoundAway = roundingMode switch
        {
            MidpointRounding.ToEven => absRemainderDoubled > count || (absRemainderDoubled == count && (quotient & 1L) != 0L),
            _ => absRemainderDoubled >= count
        };

        if (shouldRoundAway)
        {
            quotient += sumTenths >= 0 ? 1 : -1;
        }

        return quotient;
    }

    // Scale = 1 guarantees exact base-10 representation and preserves trailing '.0' (e.g., 120 -> 12.0m).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal TenthsToDecimal(long tenths)
    {
        bool isNegative = tenths < 0;
        long abs = isNegative ? -tenths : tenths;
        return new decimal((int)abs, 0, 0, isNegative, scale: 1);
    }
}
