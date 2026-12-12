using Microsoft.AspNetCore.Http;
using WSAS.Service.Auth;
using WSAS.Service.Options;
using MsOptions = Microsoft.Extensions.Options.Options;

namespace WSAS.Service.IntegrationTests.Auth;

[TestClass]
public sealed class ApiKeyValidatorTests
{
    private const string ConfiguredKey = "wsas_0123456789abcdefghijklmnopqrstuvwxyz";

    private static ApiKeyValidator CreateValidator(int maxHeaderBytes = 256)
    {
        var options = new WsasAuthenticationOptions
        {
            ApiKey = ConfiguredKey,
            HeaderName = "X-Api-Key",
            MaxHeaderBytes = maxHeaderBytes,
        };
        return new ApiKeyValidator(MsOptions.Create(options));
    }

    [TestMethod(DisplayName = "IsValid returns true when request supplies exact configured X-Api-Key header.")]
    public void IsValid_ReturnsTrueForExactMatch()
    {
        var validator = CreateValidator();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Api-Key"] = ConfiguredKey;

        bool valid = validator.IsValid(context.Request, out string failureReason);

        Assert.IsTrue(valid);
        Assert.AreEqual(string.Empty, failureReason);
    }

    [TestMethod(DisplayName = "IsValid rejects requests missing the X-Api-Key header.")]
    public void IsValid_RejectsMissingHeader()
    {
        var validator = CreateValidator();
        var context = new DefaultHttpContext();

        bool valid = validator.IsValid(context.Request, out string failureReason);

        Assert.IsFalse(valid);
        StringAssert.Contains(failureReason, "Missing");
    }

    [TestMethod(DisplayName = "IsValid rejects requests with an empty X-Api-Key header.")]
    public void IsValid_RejectsEmptyHeader()
    {
        var validator = CreateValidator();
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Api-Key"] = string.Empty;

        bool valid = validator.IsValid(context.Request, out string failureReason);

        Assert.IsFalse(valid);
        StringAssert.Contains(failureReason, "empty");
    }

    [TestMethod(DisplayName = "IsValid rejects requests with multiple X-Api-Key header values.")]
    public void IsValid_RejectsMultipleHeaders()
    {
        var validator = CreateValidator();
        var context = new DefaultHttpContext();
        context.Request.Headers.Append("X-Api-Key", ConfiguredKey);
        context.Request.Headers.Append("X-Api-Key", ConfiguredKey);

        bool valid = validator.IsValid(context.Request, out string failureReason);

        Assert.IsFalse(valid);
        StringAssert.Contains(failureReason, "Multiple");
    }

    [TestMethod(DisplayName = "IsValid rejects keys with mismatched case, wrong characters, or oversized length.")]
    public void IsValid_RejectsMismatchedAndOversizedKeys()
    {
        var validator = CreateValidator(maxHeaderBytes: 64);

        var wrongCaseContext = new DefaultHttpContext();
        wrongCaseContext.Request.Headers["X-Api-Key"] = ConfiguredKey.ToUpperInvariant();
        Assert.IsFalse(validator.IsValid(wrongCaseContext.Request, out _));

        var wrongContentContext = new DefaultHttpContext();
        wrongContentContext.Request.Headers["X-Api-Key"] = "wsas_0123456789abcdefghijklmnopqrstuvwxya";
        Assert.IsFalse(validator.IsValid(wrongContentContext.Request, out _));

        var oversizedContext = new DefaultHttpContext();
        oversizedContext.Request.Headers["X-Api-Key"] = new string('x', 65);
        Assert.IsFalse(validator.IsValid(oversizedContext.Request, out string oversizedReason));
        StringAssert.Contains(oversizedReason, "exceeds");
    }
}
