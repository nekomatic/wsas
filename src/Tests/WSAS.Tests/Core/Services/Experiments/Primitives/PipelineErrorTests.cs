using WSAS.Core.Services.Experiments.Primitives;

namespace WSAS.Tests.Core.Services.Experiments.Primitives;

[TestClass]
public sealed class PipelineErrorTests
{
    [TestMethod(DisplayName = "Reports HasLineNumber accurately for session-level and line-level errors.")]
    public void PipelineError_HasLineNumber_ReflectsPositiveLineNumber()
    {
        var sessionError = new PipelineError(PipelineErrorCode.Canceled, "Canceled.");
        var lineError = new PipelineError(PipelineErrorCode.MalformedJson, "Malformed.", 42);

        Assert.IsFalse(sessionError.HasLineNumber);
        Assert.IsTrue(lineError.HasLineNumber);
        Assert.AreEqual(42L, lineError.LineNumber);
    }
}
