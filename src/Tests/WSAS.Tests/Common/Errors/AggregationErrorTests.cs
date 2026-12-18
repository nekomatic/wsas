using WSAS.Common.Errors;

namespace WSAS.Tests.Common.Errors;

[TestClass]
public sealed class AggregationErrorTests
{
    [TestMethod(DisplayName = "Returns false for session-level zero line number and true for positive line numbers.")]
    public void HasLineNumber_DistinguishesSessionAndLineErrors()
    {
        var sessionError = new AggregationError(AggregationErrorCode.InvalidState, "Session fault");
        // ReSharper disable once RedundantArgumentDefaultValue
        var explicitZeroError = new AggregationError(AggregationErrorCode.Canceled, "Canceled", 0);
        var negativeLineError = new AggregationError(AggregationErrorCode.ParserMalformedJson, "Negative", -1);
        var lineError = new AggregationError(AggregationErrorCode.ParserInvalidTemperature, "Bad temp", 15);

        Assert.IsFalse(sessionError.HasLineNumber);
        Assert.AreEqual(0L, sessionError.LineNumber);
        Assert.IsFalse(explicitZeroError.HasLineNumber);
        Assert.IsFalse(negativeLineError.HasLineNumber);
        Assert.IsTrue(lineError.HasLineNumber);
        Assert.AreEqual(15L, lineError.LineNumber);
    }

    [TestMethod(DisplayName = "Compares code, message, and line number for value equality.")]
    public void ValueEquality_ComparesAllFields()
    {
        var a = new AggregationError(AggregationErrorCode.ParserMalformedJson, "Bad", 3);
        var b = new AggregationError(AggregationErrorCode.ParserMalformedJson, "Bad", 3);
        var c = new AggregationError(AggregationErrorCode.ParserMalformedJson, "Bad", 4);

        Assert.AreEqual(a, b);
        Assert.AreNotEqual(a, c);
    }
}
