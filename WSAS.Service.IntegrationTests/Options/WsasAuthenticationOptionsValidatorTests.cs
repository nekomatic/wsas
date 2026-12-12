using Microsoft.Extensions.Logging;
using WSAS.Service.Options;

namespace WSAS.Service.IntegrationTests.Options;

[TestClass]
public sealed class WsasAuthenticationOptionsValidatorTests
{
    private sealed class RecordingLogger : ILogger<WsasAuthenticationOptionsValidator>
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, eventId, formatter(state, exception)));
        }
    }

    [TestMethod(DisplayName = "PostConfigure trims API key and header name while leaving blank header names empty for fail-fast validation.")]
    public void PostConfigure_TrimsValuesAndPreservesBlankHeaderForValidation()
    {
        var postConfigure = new WsasAuthenticationOptionsPostConfigure();
        var validator = new WsasAuthenticationOptionsValidator(new RecordingLogger());
        var options = new WsasAuthenticationOptions
        {
            ApiKey = "  my-secret-token-0123456789abcdef  \r\n",
            HeaderName = "   ",
        };

        postConfigure.PostConfigure(name: null, options);
        var validation = validator.Validate(name: null, options);

        Assert.AreEqual("my-secret-token-0123456789abcdef", options.ApiKey);
        Assert.AreEqual(string.Empty, options.HeaderName);
        Assert.IsTrue(validation.Failed);
    }

    [TestMethod(DisplayName = "Validate succeeds with default header name when HeaderName is omitted.")]
    public void Validate_UsesDefaultHeaderNameWhenOmitted()
    {
        var postConfigure = new WsasAuthenticationOptionsPostConfigure();
        var validator = new WsasAuthenticationOptionsValidator(new RecordingLogger());
        var options = new WsasAuthenticationOptions
        {
            ApiKey = new string('k', 43),
        };

        postConfigure.PostConfigure(name: null, options);
        var validation = validator.Validate(name: null, options);

        Assert.AreEqual(WsasAuthenticationOptions.DefaultHeaderName, options.HeaderName);
        Assert.IsTrue(validation.Succeeded);
    }

    [TestMethod(DisplayName = "Validate fails when API key is missing or whitespace.")]
    [DataRow("")]
    [DataRow("   \t\r\n")]
    public void Validate_FailsForMissingOrBlankApiKey(string apiKey)
    {
        var validator = new WsasAuthenticationOptionsValidator(new RecordingLogger());
        var options = new WsasAuthenticationOptions { ApiKey = apiKey };

        var result = validator.Validate(name: null, options);

        Assert.IsTrue(result.Failed);
        StringAssert.Contains(result.FailureMessage!, "Authentication__ApiKey");
    }

    [TestMethod(DisplayName = "Validate rejects API keys containing embedded whitespace, control characters, or non-ASCII.")]
    [DataRow("abc def")]
    [DataRow("abc\tdef")]
    [DataRow("abc\ndef")]
    [DataRow("abc\u0007def")]
    [DataRow("key-ümlaut")]
    public void Validate_RejectsInvalidCharactersInApiKey(string apiKey)
    {
        var validator = new WsasAuthenticationOptionsValidator(new RecordingLogger());
        var options = new WsasAuthenticationOptions { ApiKey = apiKey };

        var result = validator.Validate(name: null, options);

        Assert.IsTrue(result.Failed);
    }

    [TestMethod(DisplayName = "Validate rejects API keys exceeding MaxHeaderBytes.")]
    public void Validate_RejectsKeyExceedingMaxHeaderBytes()
    {
        var validator = new WsasAuthenticationOptionsValidator(new RecordingLogger());
        var options = new WsasAuthenticationOptions
        {
            ApiKey = new string('a', 65),
            MaxHeaderBytes = 64,
        };

        var result = validator.Validate(name: null, options);

        Assert.IsTrue(result.Failed);
    }

    [TestMethod(DisplayName = "Validate succeeds with warning when API key is shorter than 32 characters.")]
    public void Validate_LogsWarningForShortKeyWithoutFailing()
    {
        var logger = new RecordingLogger();
        var validator = new WsasAuthenticationOptionsValidator(logger);
        var options = new WsasAuthenticationOptions { ApiKey = "short-test-key" };

        var result = validator.Validate(name: null, options);

        Assert.IsTrue(result.Succeeded);
        Assert.HasCount(1, logger.Entries);
        Assert.AreEqual(LogLevel.Warning, logger.Entries[0].Level);
        Assert.AreEqual(2000, logger.Entries[0].EventId.Id);
    }

    [TestMethod(DisplayName = "Validate succeeds cleanly with zero warnings when API key meets recommended length.")]
    public void Validate_SucceedsQuietlyForStrongKey()
    {
        var logger = new RecordingLogger();
        var validator = new WsasAuthenticationOptionsValidator(logger);
        var options = new WsasAuthenticationOptions { ApiKey = new string('k', 43) };

        var result = validator.Validate(name: null, options);

        Assert.IsTrue(result.Succeeded);
        Assert.HasCount(0, logger.Entries);
    }
}
