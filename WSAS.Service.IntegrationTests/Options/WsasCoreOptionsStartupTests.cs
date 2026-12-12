using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Core.Options;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Options;

[TestClass]
public sealed class WsasCoreOptionsStartupTests
{
    private sealed class ExceptionCapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<Exception> LoggedExceptions { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(LoggedExceptions);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(ConcurrentQueue<Exception> loggedExceptions) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (exception is not null)
                {
                    loggedExceptions.Enqueue(exception);
                }
            }
        }
    }

    [TestMethod(DisplayName = "Service startup binds custom Wsas:Core configuration values cleanly.")]
    public async Task ServiceStartup_BindsValidWsasCoreConfiguration()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Core:InitialCapacity"] = "2048",
            ["Wsas:Core:MaxUniqueStations"] = "50000",
            ["Wsas:Core:MaxLineBytes"] = "512",
            ["Wsas:Core:RoundingMode"] = "ToEven",
            ["Wsas:Core:FlushBatchSize"] = "128",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        WsasCoreOptions options = factory.Services.GetRequiredService<IOptions<WsasCoreOptions>>().Value;

        Assert.AreEqual(2048, options.InitialCapacity);
        Assert.AreEqual(50000, options.MaxUniqueStations);
        Assert.AreEqual(512, options.MaxLineBytes);
        Assert.AreEqual(MidpointRounding.ToEven, options.RoundingMode);
        Assert.AreEqual(128, options.FlushBatchSize);
    }

    [TestMethod(DisplayName = "Service startup fails fast when Wsas:Core contains unparseable values.")]
    [DataRow("MaxLineBytes", "2kb")]
    [DataRow("InitialCapacity", "many")]
    [DataRow("RoundingMode", "Bankers")]
    public void ServiceStartup_FailsFastOnUnparseableWsasCoreValue(string key, string rawValue)
    {
        AssertStartupFailsWith<InvalidOperationException>(key, rawValue);
    }

    [TestMethod(DisplayName = "Service startup fails fast via ValidateOnStart when Wsas:Core values are out of range.")]
    [DataRow("MaxLineBytes", "64")]
    [DataRow("MaxUniqueStations", "0")]
    [DataRow("FlushBatchSize", "0")]
    public void ServiceStartup_FailsFastOnOutOfRangeWsasCoreValue(string key, string rawValue)
    {
        AssertStartupFailsWith<OptionsValidationException>(key, rawValue);
    }

    private static void AssertStartupFailsWith<TExpectedException>(string key, string rawValue)
        where TExpectedException : Exception
    {
        var overrides = new Dictionary<string, string?>
        {
            [$"{WsasCoreOptions.SectionName}:{key}"] = rawValue,
        };
        var loggerProvider = new ExceptionCapturingLoggerProvider();

        using var baseFactory = new WsasWebApplicationFactory(overrides);
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider));
        });

        Exception? thrown = null;
        try
        {
            using HttpClient _ = factory.CreateClient();
            Assert.Fail($"Expected startup to fail with {typeof(TExpectedException).Name} for {key}='{rawValue}'.");
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        if (thrown is TExpectedException)
        {
            return;
        }

        // DeferredHost in WebApplicationFactory can throw ObjectDisposedException if Program.Main disposes the failed host first.
        Assert.IsInstanceOfType<ObjectDisposedException>(thrown, $"Unexpected startup exception: {thrown}");
        Assert.IsTrue(
            loggerProvider.LoggedExceptions.Any(e => e is TExpectedException),
            $"Expected Host to log {typeof(TExpectedException).Name}, logged: [{string.Join(", ", loggerProvider.LoggedExceptions.Select(e => e.GetType().Name))}].");
    }
}
