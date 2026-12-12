using System.Text;
using WSAS.Common.Errors;
using WSAS.Core.Internal.Normalization;

namespace WSAS.Tests.Core.Internal.Normalization;

[TestClass]
public sealed class StationNameNormalizerTests
{
    private readonly StationNameNormalizer _normalizer = new();

    [TestMethod(DisplayName = "StationNameNormalizer delegates length validation, folding, hashing, and Camel Case normalization cleanly.")]
    public void NormalizerMembers_DelegateToAlgorithmsConsistentResults()
    {
        byte[] input = Encoding.UTF8.GetBytes("ST. JOHN'S");
        Span<byte> foldedBuffer = stackalloc byte[StationNameNormalizer.MaxFoldedByteBufferSize];

        Assert.IsTrue(_normalizer.ValidateByteLength(input, 1).TryGetValue(out _));
        Assert.IsTrue(_normalizer.TryFoldToUtf8(input, foldedBuffer, 1).TryGetValue(out int foldedLen));
        Assert.AreEqual("st. john's", Encoding.UTF8.GetString(foldedBuffer[..foldedLen]));

        ulong hash1 = _normalizer.ComputeHash(foldedBuffer[..foldedLen], 99UL);
        ulong hash2 = StationNameAlgorithms.ComputeHash(foldedBuffer[..foldedLen], 99UL);
        Assert.AreEqual(hash2, hash1);

        Assert.IsTrue(_normalizer.TryToCamelCase(input, 1).TryGetValue(out string? camel));
        Assert.AreEqual("St. John's", camel);
    }

    [TestMethod(DisplayName = "StationNameNormalizer propagates InvalidStationName errors for out-of-range byte lengths.")]
    public void ValidateByteLength_EmptyOrOverlong_ReturnsInvalidStationName()
    {
        Assert.IsTrue(_normalizer.ValidateByteLength([], 5).TryGetError(out AggregationError emptyErr));
        Assert.AreEqual(AggregationErrorCode.InvalidStationName, emptyErr.Code);
        Assert.AreEqual(5L, emptyErr.LineNumber);

        byte[] overlong = new byte[101];
        overlong.AsSpan().Fill((byte)'a');
        Assert.IsTrue(_normalizer.ValidateByteLength(overlong, 6).TryGetError(out AggregationError longErr));
        Assert.AreEqual(AggregationErrorCode.InvalidStationName, longErr.Code);
        Assert.AreEqual(6L, longErr.LineNumber);
    }
}
