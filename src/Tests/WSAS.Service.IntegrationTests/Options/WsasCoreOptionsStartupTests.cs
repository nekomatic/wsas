using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Service.IntegrationTests.Infrastructure;
using WSAS.Service.Options;

namespace WSAS.Service.IntegrationTests.Options;

[TestClass]
public sealed class WsasCoreOptionsStartupTests
{
    [TestMethod(DisplayName = "Binds custom Wsas:Core configuration values cleanly during service startup.")]
    public async Task ServiceStartup_BindsValidWsasCoreConfiguration()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Core:InitialCapacity"] = "2048",
            ["Wsas:Core:MaxUniqueStations"] = "50000",
            ["Wsas:Core:MaxLineBytes"] = "512",
            ["Wsas:Core:RoundingMode"] = "ToEven",
            ["Wsas:Core:FlushBatchSize"] = "128",
            ["Wsas:Core:MaxRecords"] = "500000000",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        WsasCoreOptions options = factory.Services.GetRequiredService<IOptions<WsasCoreOptions>>().Value;

        Assert.AreEqual(2048, options.InitialCapacity);
        Assert.AreEqual(50000, options.MaxUniqueStations);
        Assert.AreEqual(512, options.MaxLineBytes);
        Assert.AreEqual(MidpointRounding.ToEven, options.RoundingMode);
        Assert.AreEqual(128, options.FlushBatchSize);
        Assert.AreEqual(500_000_000L, options.MaxRecords);
    }

    [TestMethod(DisplayName = "Fails startup fast when Wsas:Core contains unparseable values.")]
    [DataRow("MaxLineBytes", "2kb")]
    [DataRow("InitialCapacity", "many")]
    [DataRow("RoundingMode", "Bankers")]
    [DataRow("MaxRecords", "1000m")]
    public void ServiceStartup_FailsFastOnUnparseableWsasCoreValue(string key, string rawValue)
    {
        AssertStartupFailsWith<InvalidOperationException>(key, rawValue);
    }

    [TestMethod(DisplayName = "Fails startup fast via ValidateOnStart when Wsas:Core values are out of range.")]
    [DataRow("MaxLineBytes", "64")]
    [DataRow("MaxUniqueStations", "0")]
    [DataRow("FlushBatchSize", "0")]
    [DataRow("MaxRecords", "0")]
    [DataRow("MaxRecords", "-1")]
    [DataRow("MaxRecords", "1000000001")]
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
