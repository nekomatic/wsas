using WSAS.Core;
using WSAS.Core.Configuration;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Configuration;

[TestClass]
public sealed class WsasCoreConfigurationValidatorTests
{
    [TestMethod(DisplayName = "Accepts default WsasCoreConfigurationSnapshot values during validation.")]
    public void TryValidate_AcceptsDefaults()
    {
        Assert.IsTrue(WsasCoreConfigurationValidator.TryValidate(WsasCoreConfigurationSnapshot.Default, out string? error));
        Assert.IsNull(error);
    }

    [TestMethod(DisplayName = "Accepts inclusive boundary values for capacity, line length, batch size, and ToEven rounding.")]
    public void TryValidate_AcceptsInclusiveBoundaryValues()
    {
        var snapshot = new WsasCoreConfigurationSnapshot(
            initialCapacity: 1,
            maxUniqueStations: 1,
            maxLineBytes: 128,
            roundingMode: MidpointRounding.ToEven,
            flushBatchSize: 1,
            maxRecords: 1);

        Assert.IsTrue(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNull(error);
    }

    [TestMethod(DisplayName = "Rejects non-positive MaxUniqueStations values during validation.")]
    [DataRow(0)]
    public void TryValidate_RejectsNonPositiveMaxUniqueStations(int maxUniqueStations)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(
            initialCapacity: 1,
            maxUniqueStations: maxUniqueStations);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("MaxUniqueStations", error);
    }

    [TestMethod(DisplayName = "Rejects InitialCapacity values below 1 or above MaxUniqueStations during validation.")]
    [DataRow(0, 100)]
    [DataRow(101, 100)]
    public void TryValidate_RejectsOutOfRangeInitialCapacity(int initialCapacity, int maxUniqueStations)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(
            initialCapacity: initialCapacity,
            maxUniqueStations: maxUniqueStations);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("InitialCapacity", error);
    }

    [TestMethod(DisplayName = "Rejects MaxLineBytes values below 128 bytes during validation.")]
    [DataRow(127)]
    public void TryValidate_RejectsMaxLineBytesBelowMinimum(int maxLineBytes)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(maxLineBytes: maxLineBytes);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("MaxLineBytes", error);
    }

    [TestMethod(DisplayName = "Rejects unsupported MidpointRounding modes during validation.")]
    [DataRow(MidpointRounding.ToZero)]
    [DataRow(MidpointRounding.ToPositiveInfinity)]
    [DataRow((MidpointRounding)999)]
    public void TryValidate_RejectsUnsupportedRoundingModes(MidpointRounding roundingMode)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(roundingMode: roundingMode);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("RoundingMode", error);
    }

    [TestMethod(DisplayName = "Rejects FlushBatchSize values below 1 during validation.")]
    [DataRow(0)]
    public void TryValidate_RejectsNonPositiveFlushBatchSize(int flushBatchSize)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(flushBatchSize: flushBatchSize);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("FlushBatchSize", error);
    }

    [TestMethod(DisplayName = "Rejects MaxRecords values below 1 or above DefaultMaxRecords during validation.")]
    [DataRow(0L)]
    [DataRow(-5L)]
    [DataRow(IWsasCoreConfiguration.DefaultMaxRecords + 1L)]
    public void TryValidate_RejectsOutOfRangeMaxRecords(long maxRecords)
    {
        var snapshot = new WsasCoreConfigurationSnapshot(maxRecords: maxRecords);

        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNotNull(error);
        Assert.Contains("MaxRecords", error);
    }

    [TestMethod(DisplayName = "Validates consumer IWsasCoreConfiguration DTOs consistently through WsasCoreFactory.TryValidateConfiguration.")]
    public void FactoryTryValidateConfiguration_DelegatesToValidator()
    {
        var validDto = new MutableTestCoreConfiguration();
        Assert.IsTrue(WsasCoreFactory.TryValidateConfiguration(validDto, out string? validError));
        Assert.IsNull(validError);

        validDto.MaxLineBytes = 64;
        Assert.IsFalse(WsasCoreFactory.TryValidateConfiguration(validDto, out string? invalidError));
        Assert.IsNotNull(invalidError);
        Assert.Contains("MaxLineBytes", invalidError);
    }

    [TestMethod(DisplayName = "Accepts inclusive upper boundary values for MaxUniqueStations, MaxLineBytes, and FlushBatchSize.")]
    public void TryValidate_AcceptsInclusiveUpperBoundaries()
    {
        var snapshot = new WsasCoreConfigurationSnapshot(
            initialCapacity: 1_024,
            maxUniqueStations: WsasCoreConfigurationValidator.MaxAllowedUniqueStations,
            maxLineBytes: WsasCoreConfigurationValidator.MaxAllowedLineBytes,
            roundingMode: MidpointRounding.AwayFromZero,
            flushBatchSize: WsasCoreConfigurationValidator.MaxAllowedFlushBatchSize,
            maxRecords: IWsasCoreConfiguration.DefaultMaxRecords);

        Assert.IsTrue(WsasCoreConfigurationValidator.TryValidate(snapshot, out string? error));
        Assert.IsNull(error);
    }

    [TestMethod(DisplayName = "Rejects configuration values exceeding MaxUniqueStations, MaxLineBytes, or FlushBatchSize upper bounds.")]
    public void TryValidate_RejectsValuesAboveUpperBounds()
    {
        var tooManyStations = new WsasCoreConfigurationSnapshot(
            maxUniqueStations: WsasCoreConfigurationValidator.MaxAllowedUniqueStations + 1);
        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(tooManyStations, out string? stationsErr));
        Assert.Contains("MaxUniqueStations", stationsErr!);

        var lineTooLarge = new WsasCoreConfigurationSnapshot(
            maxLineBytes: WsasCoreConfigurationValidator.MaxAllowedLineBytes + 1);
        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(lineTooLarge, out string? lineErr));
        Assert.Contains("MaxLineBytes", lineErr!);

        var batchTooLarge = new WsasCoreConfigurationSnapshot(
            flushBatchSize: WsasCoreConfigurationValidator.MaxAllowedFlushBatchSize + 1);
        Assert.IsFalse(WsasCoreConfigurationValidator.TryValidate(batchTooLarge, out string? batchErr));
        Assert.Contains("FlushBatchSize", batchErr!);
    }
}
