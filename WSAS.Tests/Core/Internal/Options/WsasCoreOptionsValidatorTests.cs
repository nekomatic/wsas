using Microsoft.Extensions.Options;
using WSAS.Core.Internal.Options;
using WSAS.Core.Options;

namespace WSAS.Tests.Core.Internal.Options;

[TestClass]
public sealed class WsasCoreOptionsValidatorTests
{
    private readonly WsasCoreOptionsValidator _validator = new();

    [TestMethod(DisplayName = "Validate accepts default WsasCoreOptions values.")]
    public void Validate_AcceptsDefaults()
    {
        ValidateOptionsResult result = _validator.Validate(null, new WsasCoreOptions());

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod(DisplayName = "Validate accepts inclusive boundary values for capacity, line length, batch size, and ToEven rounding.")]
    public void Validate_AcceptsInclusiveBoundaryValues()
    {
        var options = new WsasCoreOptions
        {
            InitialCapacity = 1,
            MaxUniqueStations = 1,
            MaxLineBytes = 128,
            FlushBatchSize = 1,
            RoundingMode = MidpointRounding.ToEven
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod(DisplayName = "Validate rejects non-positive MaxUniqueStations values.")]
    [DataRow(0)]
    [DataRow(-1)]
    public void Validate_RejectsNonPositiveMaxUniqueStations(int maxUniqueStations)
    {
        var options = new WsasCoreOptions
        {
            InitialCapacity = 1,
            MaxUniqueStations = maxUniqueStations
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("MaxUniqueStations", result.FailureMessage ?? string.Empty);
    }

    [TestMethod(DisplayName = "Validate rejects InitialCapacity values below 1 or above MaxUniqueStations.")]
    [DataRow(0, 100)]
    [DataRow(-5, 100)]
    [DataRow(101, 100)]
    public void Validate_RejectsOutOfRangeInitialCapacity(int initialCapacity, int maxUniqueStations)
    {
        var options = new WsasCoreOptions
        {
            InitialCapacity = initialCapacity,
            MaxUniqueStations = maxUniqueStations
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("InitialCapacity", result.FailureMessage ?? string.Empty);
    }

    [TestMethod(DisplayName = "Validate rejects MaxLineBytes below 128 bytes.")]
    [DataRow(127)]
    [DataRow(0)]
    [DataRow(-1)]
    public void Validate_RejectsMaxLineBytesBelowMinimum(int maxLineBytes)
    {
        var options = new WsasCoreOptions
        {
            MaxLineBytes = maxLineBytes
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("MaxLineBytes", result.FailureMessage ?? string.Empty);
    }

    [TestMethod(DisplayName = "Validate rejects unsupported MidpointRounding modes.")]
    [DataRow(MidpointRounding.ToZero)]
    [DataRow(MidpointRounding.ToPositiveInfinity)]
    [DataRow((MidpointRounding)999)]
    public void Validate_RejectsUnsupportedRoundingModes(MidpointRounding roundingMode)
    {
        var options = new WsasCoreOptions
        {
            RoundingMode = roundingMode
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("RoundingMode", result.FailureMessage ?? string.Empty);
    }

    [TestMethod(DisplayName = "Validate rejects FlushBatchSize values below 1.")]
    [DataRow(0)]
    [DataRow(-5)]
    public void Validate_RejectsNonPositiveFlushBatchSize(int flushBatchSize)
    {
        var options = new WsasCoreOptions
        {
            FlushBatchSize = flushBatchSize
        };

        ValidateOptionsResult result = _validator.Validate(null, options);

        Assert.IsTrue(result.Failed);
        Assert.Contains("FlushBatchSize", result.FailureMessage ?? string.Empty);
    }
}
