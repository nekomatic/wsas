using WSAS.Common.Primitives;

namespace WSAS.Tests.Common.Primitives;

[TestClass]
public sealed class UnitTests
{
    [TestMethod(DisplayName = "Equals returns true for all Unit instances and ignores non-Unit objects.")]
    public void Equals_AllInstancesEqual()
    {
        Unit a = Unit.Value;
        Unit b = default;

        Assert.IsTrue(a.Equals(b));
        Assert.IsTrue(a == b);
        Assert.IsFalse(a != b);
        Assert.IsTrue(a.Equals((object)b));
        Assert.IsFalse(a.Equals("not-a-unit"));
        Assert.IsFalse(a.Equals(null));
    }

    [TestMethod(DisplayName = "GetHashCode and ToString return deterministic zero hash and unit notation.")]
    public void GetHashCodeAndToString_ReturnExpectedValues()
    {
        Assert.AreEqual(0, Unit.Value.GetHashCode());
        Assert.AreEqual("()", Unit.Value.ToString());
    }
}
