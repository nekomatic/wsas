namespace WSAS.Core.Services.Experiments;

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

    public readonly StationSummary ToSummary(string stationName)
    {
        long meanTenths = RoundMeanTenths(SumTenths, Count);
        return new StationSummary(
            stationName,
            MinTenths / PipelineConstants.TemperatureDecimalScale,
            meanTenths / PipelineConstants.TemperatureDecimalScale,
            MaxTenths / PipelineConstants.TemperatureDecimalScale);
    }

    // Exact fixed-point midpoint rounding away from zero without floating-point drift.
    internal static long RoundMeanTenths(long sumTenths, long count)
    {
        if (count <= 0)
        {
            return 0;
        }

        long quotient = sumTenths / count;
        long remainder = sumTenths % count;
        long absRemainderDoubled = Math.Abs(remainder) * 2;
        if (absRemainderDoubled >= count)
        {
            quotient += sumTenths >= 0 ? 1 : -1;
        }

        return quotient;
    }
}