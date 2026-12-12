using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Http;

[TestClass]
public sealed class ServiceLifecycleLoggingTests
{
    [TestMethod(DisplayName = "Emits startup, configuration, and graceful shutdown lifecycle logs without leaking API keys.")]
    public async Task ServiceStartupAndShutdown_EmitsLifecycleLogsWithoutSecretLeakage()
    {
        var provider = new RecordingLoggerProvider();

        await using (var baseFactory = new WsasWebApplicationFactory(environmentName: "Development"))
        await using (WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(provider);
            });
        }))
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
        await using (WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging =>
            {
                logging.AddProvider(provider);
            });
        }))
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

    [TestMethod(DisplayName = "Exports only Program publicly from the WSAS.Service assembly.")]
    public void AssemblyExportedTypes_ExposesOnlyProgramPublicly()
    {
        Type[] exported = typeof(Program).Assembly.GetExportedTypes();

        Assert.HasCount(1, exported);
        Assert.AreEqual(typeof(Program), exported[0]);
    }
}
