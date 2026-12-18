using WSAS.Core.Services.Experiments.Configuration;

namespace WSAS.Tests.Core.Services.Experiments.Configuration;

[TestClass]
public sealed class PipelineOptionsTests
{
    [TestMethod(DisplayName = "Replaces non-positive option values with defaults when normalizing PipelineOptions.")]
    public void PipelineOptions_Normalize_AppliesDefaultsForNonPositiveValues()
    {
        PipelineOptions normalized = default(PipelineOptions).Normalize();

        Assert.AreEqual(1024, normalized.MaxLineBytes);
        Assert.AreEqual(100_000, normalized.MaxUniqueStations);
        Assert.AreEqual(1_000_000_000L, normalized.MaxRecords);
        Assert.AreEqual(PipelineConstants.DefaultInitialStationCapacity, normalized.InitialStationCapacity);
        Assert.AreEqual(MidpointRounding.AwayFromZero, normalized.RoundingMode);

        PipelineOptions custom = new PipelineOptions(2048, 500, 10_000, 128, MidpointRounding.ToEven, SkipWhitespaceOnlyLines: false).Normalize();

        Assert.AreEqual(2048, custom.MaxLineBytes);
        Assert.AreEqual(500, custom.MaxUniqueStations);
        Assert.AreEqual(10_000L, custom.MaxRecords);
        Assert.AreEqual(128, custom.InitialStationCapacity);
        Assert.AreEqual(MidpointRounding.ToEven, custom.RoundingMode);
        Assert.IsFalse(custom.SkipWhitespaceOnlyLines);
    }
}
