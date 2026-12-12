using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Service.IntegrationTests.Infrastructure;
using WSAS.Service.Options;

namespace WSAS.Service.IntegrationTests.Options;

[TestClass]
public sealed class WsasStreamingOptionsTests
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

    [TestMethod(DisplayName = "ApplyTo sets finite Kestrel defaults for body size, min data rate, and timeouts.")]
    public void ApplyTo_UsesFiniteDefaults()
    {
        var options = new WsasStreamingOptions();

        var validation = new WsasStreamingOptionsValidator().Validate(name: null, options);
        var limits = new KestrelServerLimits();
        options.ApplyTo(limits);

        Assert.IsTrue(validation.Succeeded);
        Assert.AreEqual(WsasStreamingOptions.DefaultMaxRequestBodyBytes, limits.MaxRequestBodySize);
        Assert.IsNotNull(limits.MinRequestBodyDataRate);
        Assert.AreEqual(WsasStreamingOptions.DefaultMinRequestBodyBytesPerSecond, limits.MinRequestBodyDataRate.BytesPerSecond);
        Assert.AreEqual(TimeSpan.FromSeconds(WsasStreamingOptions.DefaultMinRequestBodyGracePeriodSeconds), limits.MinRequestBodyDataRate.GracePeriod);
        Assert.AreEqual(TimeSpan.FromSeconds(WsasStreamingOptions.DefaultRequestHeadersTimeoutSeconds), limits.RequestHeadersTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(WsasStreamingOptions.DefaultKeepAliveTimeoutSeconds), limits.KeepAliveTimeout);
        Assert.AreEqual(WsasStreamingOptions.DefaultShutdownTimeoutSeconds, options.ShutdownTimeoutSeconds);
    }

    [TestMethod(DisplayName = "Service startup binds custom Wsas:Streaming configuration values via source-generated BindConfiguration.")]
    public async Task ServiceStartup_BindsCustomStreamingConfiguration()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Streaming:MaxRequestBodyBytes"] = "50000000000",
            ["Wsas:Streaming:MinRequestBodyBytesPerSecond"] = "4096.5",
            ["Wsas:Streaming:MinRequestBodyGracePeriodSeconds"] = "15",
            ["Wsas:Streaming:RequestHeadersTimeoutSeconds"] = "45",
            ["Wsas:Streaming:KeepAliveTimeoutSeconds"] = "90",
            ["Wsas:Streaming:ShutdownTimeoutSeconds"] = "180",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        WsasStreamingOptions options = factory.Services.GetRequiredService<IOptions<WsasStreamingOptions>>().Value;
        HostOptions hostOptions = factory.Services.GetRequiredService<IOptions<HostOptions>>().Value;
        var limits = new KestrelServerLimits();
        options.ApplyTo(limits);

        Assert.AreEqual(50_000_000_000L, limits.MaxRequestBodySize);
        Assert.IsNotNull(limits.MinRequestBodyDataRate);
        Assert.AreEqual(4096.5d, limits.MinRequestBodyDataRate.BytesPerSecond);
        Assert.AreEqual(TimeSpan.FromSeconds(15), limits.MinRequestBodyDataRate.GracePeriod);
        Assert.AreEqual(TimeSpan.FromSeconds(45), limits.RequestHeadersTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(90), limits.KeepAliveTimeout);
        Assert.AreEqual(TimeSpan.FromSeconds(180), hostOptions.ShutdownTimeout);
    }

    [TestMethod(DisplayName = "Service startup fails fast when non-numeric or 'null' values are supplied in Wsas:Streaming.")]
    [DataRow("MaxRequestBodyBytes", "null")]
    [DataRow("MaxRequestBodyBytes", "twenty-gb")]
    [DataRow("MinRequestBodyBytesPerSecond", "null")]
    [DataRow("MinRequestBodyBytesPerSecond", "fast")]
    [DataRow("MinRequestBodyGracePeriodSeconds", "10s")]
    [DataRow("RequestHeadersTimeoutSeconds", "none")]
    [DataRow("KeepAliveTimeoutSeconds", "abc")]
    [DataRow("ShutdownTimeoutSeconds", "2m")]
    public void ServiceStartup_FailsFastOnUnparseableConfigurationValue(string key, string rawValue)
    {
        var overrides = new Dictionary<string, string?>
        {
            [$"{WsasStreamingOptions.SectionName}:{key}"] = rawValue,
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
            Assert.Fail($"Expected startup to fail with InvalidOperationException for {key}='{rawValue}'.");
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        if (thrown is InvalidOperationException)
        {
            return;
        }

        Assert.IsInstanceOfType<ObjectDisposedException>(thrown, $"Unexpected startup exception: {thrown}");
        Assert.IsTrue(
            loggerProvider.LoggedExceptions.Any(e => e is InvalidOperationException),
            $"Expected Host to log InvalidOperationException, logged: [{string.Join(", ", loggerProvider.LoggedExceptions.Select(e => e.GetType().Name))}].");
    }

    [TestMethod(DisplayName = "Validate fails when numeric bounds for streaming limits or timeouts are out of range.")]
    [DataRow(0L, 1024d, 30, 30, 130, 120)]
    [DataRow(-1L, 1024d, 30, 30, 130, 120)]
    [DataRow(1024L, 0d, 30, 30, 130, 120)]
    [DataRow(1024L, -5d, 30, 30, 130, 120)]
    [DataRow(1024L, double.NaN, 30, 30, 130, 120)]
    [DataRow(1024L, double.PositiveInfinity, 30, 30, 130, 120)]
    [DataRow(1024L, 1024d, 1, 30, 130, 120)]
    [DataRow(1024L, 1024d, 30, 0, 130, 120)]
    [DataRow(1024L, 1024d, 30, 30, 0, 120)]
    [DataRow(1024L, 1024d, 30, 30, 130, 0)]
    public void Validate_FailsOnOutOfRangeValues(
        long maxBodyBytes,
        double minBytesPerSecond,
        int graceSeconds,
        int headersTimeoutSeconds,
        int keepAliveTimeoutSeconds,
        int shutdownTimeoutSeconds)
    {
        var options = new WsasStreamingOptions
        {
            MaxRequestBodyBytes = maxBodyBytes,
            MinRequestBodyBytesPerSecond = minBytesPerSecond,
            MinRequestBodyGracePeriodSeconds = graceSeconds,
            RequestHeadersTimeoutSeconds = headersTimeoutSeconds,
            KeepAliveTimeoutSeconds = keepAliveTimeoutSeconds,
            ShutdownTimeoutSeconds = shutdownTimeoutSeconds,
        };

        var validation = new WsasStreamingOptionsValidator().Validate(name: null, options);

        Assert.IsTrue(validation.Failed);
    }
}
