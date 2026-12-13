using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Http;

[TestClass]
[SuppressMessage("ReSharper", "MergeIntoPattern")]
public sealed class ServiceLifecycleLoggingTests
{
    [TestMethod(DisplayName = "Emits startup, configuration, and graceful shutdown lifecycle logs without leaking API keys.")]
    public async Task ServiceStartupAndShutdown_EmitsLifecycleLogsWithoutSecretLeakage()
    {
        var provider = new RecordingLoggerProvider();

        await using (var baseFactory = new WsasWebApplicationFactory(environmentName: "Development"))
        await using (WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => { logging.AddProvider(provider); }); }))
        {
            using HttpClient client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);
            using HttpResponseMessage health = await client.GetAsync("/health");
            health.EnsureSuccessStatusCode();

            using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json");
            Assert.AreEqual(HttpStatusCode.OK, openApi.StatusCode);
        }

        var entries = provider.Entries.ToArray();

        Assert.IsTrue(entries.Any(e => e.EventId == 2005 && e.Level == LogLevel.Debug), "Expected HostPipelineBuilding debug log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2006 && e.Level == LogLevel.Debug), "Expected AuthenticationMiddlewareRegistered debug log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2007 && e.Level == LogLevel.Information), "Expected DevelopmentOpenApiMapped info log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2008 && e.Level == LogLevel.Information), "Expected WeatherEndpointsMapped info log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2009 && e.Level == LogLevel.Information), "Expected ServiceStarted info log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2010 && e.Level == LogLevel.Debug), "Expected ServiceConfigurationDetails debug log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2011 && e.Level == LogLevel.Information), "Expected ServiceStopping info log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2012 && e.Level == LogLevel.Information), "Expected ServiceStopped info log.");

        Assert.IsFalse(
            entries.Any(e => e.Message.Contains(WsasWebApplicationFactory.DefaultTestApiKey, StringComparison.Ordinal)),
            "API key secret must never be logged.");
    }

    [TestMethod(DisplayName = "Hides Debug lifecycle logs and OpenAPI endpoint by default when running in Production.")]
    public async Task ServiceStartup_InProduction_HidesDebugLogsAndOpenApi()
    {
        var provider = new RecordingLoggerProvider();

        await using (var baseFactory = new WsasWebApplicationFactory(environmentName: "Production"))
        await using (WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => { logging.AddProvider(provider); }); }))
        {
            using HttpClient client = factory.CreateClient();
            client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

            using HttpResponseMessage openApi = await client.GetAsync("/openapi/v1.json");
            Assert.AreEqual(HttpStatusCode.NotFound, openApi.StatusCode);
        }

        var entries = provider.Entries.ToArray();

        Assert.IsTrue(entries.Any(e => e.EventId == 2008 && e.Level == LogLevel.Information), "Expected WeatherEndpointsMapped info log.");
        Assert.IsTrue(entries.Any(e => e.EventId == 2009 && e.Level == LogLevel.Information), "Expected ServiceStarted info log.");
        Assert.IsFalse(entries.Any(e => e.EventId == 2007), "Did not expect DevelopmentOpenApiMapped log in Production.");
        Assert.IsFalse(entries.Any(e => e.EventId is 2005 or 2006 or 2010), "Did not expect Debug lifecycle logs in Production by default.");
    }

    [TestMethod(DisplayName = "Configures json console formatter in Production, simple in Development, and honors runtime overrides.")]
    [DataRow("Production", null, "json")]
    [DataRow("Development", null, "simple")]
    [DataRow("Production", "simple", "simple")]
    public async Task ConsoleLogging_FormatterSelection_MatchesEnvironmentAndOverride(
        string environmentName,
        string? formatterOverride,
        string expectedFormatterName)
    {
        await using var baseFactory = new WsasWebApplicationFactory(environmentName: environmentName);
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            if (formatterOverride is not null)
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Logging:Console:FormatterName"] = formatterOverride
                    });
                });
            }
        });

        ConsoleLoggerOptions consoleOptions = factory.Services
            .GetRequiredService<IOptions<ConsoleLoggerOptions>>()
            .Value;

        Assert.AreEqual(expectedFormatterName, consoleOptions.FormatterName);
        Assert.AreEqual(LogLevel.None, consoleOptions.LogToStandardErrorThreshold);
    }

    [TestMethod(DisplayName = "Never logs configured or incoming API keys when rejecting unauthorized requests.")]
    public async Task UnauthorizedRequest_WarningLog_RedactsAllSecrets()
    {
        var provider = new RecordingLoggerProvider();
        const string badKey = "attacker-supplied-bad-key-1234567890";

        await using var baseFactory = new WsasWebApplicationFactory(environmentName: "Production");
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(provider)); });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", badKey);
        using HttpResponseMessage resp = await client.GetAsync("/health");

        Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);

        var entries = provider.Entries.ToArray();
        Assert.IsTrue(entries.Any(e => e.EventId == 2001 && e.Level == LogLevel.Warning));
        Assert.IsFalse(entries.Any(e => e.Message.Contains(WsasWebApplicationFactory.DefaultTestApiKey, StringComparison.Ordinal)));
        Assert.IsFalse(entries.Any(e => e.Message.Contains(badKey, StringComparison.Ordinal)));
    }

    [TestMethod(DisplayName = "Exports only Program publicly from the WSAS.Service assembly.")]
    public void AssemblyExportedTypes_ExposesOnlyProgramPublicly()
    {
        Type[] exported = typeof(Program).Assembly.GetExportedTypes();

        Assert.HasCount(1, exported);
        Assert.AreEqual(typeof(Program), exported[0]);
    }

    [TestMethod(DisplayName = "Emits boundary logs 2013, 2014, and 2004 on /api/weather/aggregate with zero metric logs.")]
    public async Task StandardAggregateEndpoint_EmitsBoundaryLogsOnlyWithoutMetrics()
    {
        var provider = new RecordingLoggerProvider();

        await using var baseFactory = new WsasWebApplicationFactory(environmentName: "Production");
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(provider)); });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string payload = JsonlPayloadBuilder.Measurements(
        [
            (BakedStations.HamburgLower, 12.0),
            (BakedStations.HamburgUpper, 34.2),
        ]);

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(JsonlPayloadBuilder.AggregateLine("Hamburg", 12.0, 23.1, 34.2), body);

        var entries = provider.Entries.ToArray();
        int[] requestEvents = entries
            .Where(e => e.EventId is 2013 or 2014 or 2004)
            .Select(e => e.EventId)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 2013, 2014, 2004 }, requestEvents);
        Assert.IsFalse(entries.Any(e => e.EventId is 1006 or 1007 or 1008 or 2015), "Standard endpoint must never emit metric logs.");
    }
}
