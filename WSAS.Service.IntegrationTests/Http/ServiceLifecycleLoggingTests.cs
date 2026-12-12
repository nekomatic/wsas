using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Http;

[TestClass]
public sealed class ServiceLifecycleLoggingTests
{
    private sealed class RecordingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, int EventId, string Message)> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new RecordingLogger(Entries);

        public void Dispose()
        {
        }

        private sealed class RecordingLogger : ILogger
        {
            private readonly ConcurrentQueue<(LogLevel Level, int EventId, string Message)> _entries;

            public RecordingLogger(ConcurrentQueue<(LogLevel Level, int EventId, string Message)> entries)
            {
                _entries = entries;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                _entries.Enqueue((logLevel, eventId.Id, formatter(state, exception)));
            }
        }
    }

    [TestMethod(DisplayName = "Service emits startup, configuration, and graceful shutdown lifecycle logs without leaking API keys.")]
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
}
