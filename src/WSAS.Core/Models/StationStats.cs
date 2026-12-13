using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WSAS.Core.Models;

[StructLayout(LayoutKind.Sequential)]
internal struct StationStats
{
    internal long SumTenths;
    internal long Count;
    internal short MinTenths;
    internal short MaxTenths;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static StationStats Create(short firstTenths) => new()
    {
        SumTenths = firstTenths,
        Count = 1,
        MinTenths = firstTenths,
        MaxTenths = firstTenths
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Record(short tenths)
    {
        SumTenths += tenths;
        Count++;
        if (tenths < MinTenths)
        {
            MinTenths = tenths;
        }

        if (tenths > MaxTenths)
        {
            MaxTenths = tenths;
        }
    }

    internal void Merge(in StationStats other)
    {
        if (other.Count <= 0)
        {
            return;
        }

        if (Count <= 0)
        {
            this = other;
            return;
        }

        SumTenths += other.SumTenths;
        Count += other.Count;
        if (other.MinTenths < MinTenths)
        {
            MinTenths = other.MinTenths;
        }

        if (other.MaxTenths > MaxTenths)
        {
            MaxTenths = other.MaxTenths;
        }
    }

    internal readonly bool TryComputeMeanTenths(MidpointRounding roundingMode, out short meanTenths)
    {
        meanTenths = 0;
        if (Count <= 0 || roundingMode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven))
        {
            return false;
        }

        long quotient = SumTenths / Count;
        long remainder = SumTenths % Count;
        if (remainder == 0)
        {
            meanTenths = (short)quotient;
            return true;
        }

        ulong absRemainder = remainder < 0 ? (ulong)(-remainder) : (ulong)remainder;
        ulong absRemDoubled = absRemainder * 2UL;
        ulong countUnsigned = (ulong)Count;

        bool roundAwayFromZero;
        switch (roundingMode)
        {
            case MidpointRounding.AwayFromZero:
                roundAwayFromZero = absRemDoubled >= countUnsigned;
                break;
            case MidpointRounding.ToEven:
                roundAwayFromZero = absRemDoubled > countUnsigned || (absRemDoubled == countUnsigned && (quotient & 1L) != 0);
                break;
            // ReSharper disable once UnreachableSwitchCaseDueToIntegerAnalysis
            default:
                return false;
        }

        if (roundAwayFromZero)
        {
            quotient += remainder > 0 ? 1 : -1;
        }

        meanTenths = (short)quotient;
        return true;
    }
}
