using Microsoft.Extensions.Options;
using WSAS.Core.Internal.Options;
using WSAS.Core.Options;

namespace WSAS.Tests.Core.Internal.Options;

[TestClass]
public sealed class WsasCoreOptionsValidatorTests
{
    private readonly WsasCoreOptionsValidator _validator = new();

    [TestMethod(DisplayName = "Accepts default WsasCoreOptions values during validation.")]
    public void Validate_AcceptsDefaults()
    {
        ValidateOptionsResult result = _validator.Validate(null, new WsasCoreOptions());

        Assert.IsTrue(result.Succeeded);
    }

    [TestMethod(DisplayName = "Accepts inclusive boundary values for capacity, line length, batch size, and ToEven rounding.")]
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

    [TestMethod(DisplayName = "Rejects non-positive MaxUniqueStations values during validation.")]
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

    [TestMethod(DisplayName = "Rejects InitialCapacity values below 1 or above MaxUniqueStations during validation.")]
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

    [TestMethod(DisplayName = "Rejects MaxLineBytes values below 128 bytes during validation.")]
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

    [TestMethod(DisplayName = "Rejects unsupported MidpointRounding modes during validation.")]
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

    [TestMethod(DisplayName = "Rejects FlushBatchSize values below 1 during validation.")]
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
