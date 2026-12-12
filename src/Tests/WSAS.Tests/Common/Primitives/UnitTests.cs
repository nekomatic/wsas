using WSAS.Common.Primitives;

namespace WSAS.Tests.Common.Primitives;

[TestClass]
public sealed class UnitTests
{
    [TestMethod(DisplayName = "Returns true for all Unit instances and false for non-Unit objects when comparing equality.")]
    public void Equals_AllInstancesEqual()
    {
        Unit a = Unit.Value;
        Unit b = default;

        Assert.IsTrue(a.Equals(b));
        Assert.IsTrue(a == b);
        Assert.IsFalse(a != b);
        Assert.IsTrue(a.Equals((object)b));
        object unrelated = "not-a-unit";
        Assert.IsFalse(a.Equals(unrelated));
        Assert.IsFalse(a.Equals(null));
    }

    [TestMethod(DisplayName = "Returns deterministic zero hash code and unit notation from GetHashCode and ToString.")]
    public void GetHashCodeAndToString_ReturnExpectedValues()
    {
        Assert.AreEqual(0, Unit.Value.GetHashCode());
        Assert.AreEqual("()", Unit.Value.ToString());
    }
}
