using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Http;

[TestClass]
public sealed class AuthenticationPipelineTests
{
    private sealed class CallCounter
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Increment() => Interlocked.Increment(ref _count);
    }

    private sealed class CountingAggregatorFactory(IWeatherAggregatorFactory inner, CallCounter counter) : IWeatherAggregatorFactory
    {
        public IWeatherAggregator Create()
        {
            counter.Increment();
            return inner.Create();
        }

        public IWeatherAggregator Create(string correlationId)
        {
            counter.Increment();
            return inner.Create(correlationId);
        }

        public IWeatherAggregator Create(string correlationId, bool enableMetrics)
        {
            counter.Increment();
            return inner.Create(correlationId, enableMetrics);
        }
    }

    [TestMethod(DisplayName = "Fails closed at startup in Production when Authentication:ApiKey is empty.")]
    public void ServiceStartup_FailsClosedWhenApiKeyIsEmptyInProduction()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Authentication:ApiKey"] = string.Empty,
        };

        using var factory = new WsasWebApplicationFactory(overrides, environmentName: "Production");
        Assert.Throws<OptionsValidationException>(factory.CreateClient);
    }

    [TestMethod(DisplayName = "Rejects missing, empty, invalid, and duplicate X-Api-Key headers with 401 ProblemDetails across all routes.")]
    public async Task Endpoints_Return401ForInvalidAuthentication()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();

        // Missing header on GET /health
        using HttpResponseMessage healthNoKey = await client.GetAsync("/health");
        Assert.AreEqual(HttpStatusCode.Unauthorized, healthNoKey.StatusCode);
        Assert.Contains(h => h.Scheme == "ApiKey", healthNoKey.Headers.WwwAuthenticate);
        Assert.IsTrue(healthNoKey.Headers.ConnectionClose);

        // Missing header on POST /api/weather/aggregate
        using var noKeyReq = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate");
        noKeyReq.Content = new StringContent(
            JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
            Encoding.UTF8,
            "application/x-ndjson");
        using HttpResponseMessage noKeyResp = await client.SendAsync(noKeyReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, noKeyResp.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await noKeyResp.Content.ReadAsStringAsync());
        Assert.AreEqual(401, doc.RootElement.GetProperty("status").GetInt32());

        // Wrong key
        using var wrongKeyReq = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate");
        wrongKeyReq.Content = new StringContent(
            JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
            Encoding.UTF8,
            "application/x-ndjson");
        wrongKeyReq.Headers.Add("X-Api-Key", "wrong-key");
        using HttpResponseMessage wrongKeyResp = await client.SendAsync(wrongKeyReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, wrongKeyResp.StatusCode);

        // Empty header
        using var emptyKeyReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        emptyKeyReq.Headers.Add("X-Api-Key", string.Empty);
        using HttpResponseMessage emptyKeyResp = await client.SendAsync(emptyKeyReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, emptyKeyResp.StatusCode);

        // Duplicate headers
        using var dupKeyReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        dupKeyReq.Headers.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);
        dupKeyReq.Headers.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);
        using HttpResponseMessage dupKeyResp = await client.SendAsync(dupKeyReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, dupKeyResp.StatusCode);

        // Unknown route without key also returns 401
        using HttpResponseMessage unknownResp = await client.GetAsync("/nonexistent-route");
        Assert.AreEqual(HttpStatusCode.Unauthorized, unknownResp.StatusCode);
    }

    [TestMethod(DisplayName = "Grants access to health endpoint and returns 200 JSON when X-Api-Key is valid.")]
    public async Task HealthEndpoint_Returns200WithValidApiKey()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using HttpResponseMessage response = await client.GetAsync("/health");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("healthy", doc.RootElement.GetProperty("status").GetString());
    }

    [TestMethod(DisplayName = "Short-circuits unauthorized POST requests before creating any IWeatherAggregator session.")]
    public async Task UnauthorizedRequest_DoesNotInvokeAggregatorFactory()
    {
        var createCounter = new CallCounter();

        await using var factory = new WsasWebApplicationFactory();
        await using WebApplicationFactory<Program> customFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                ServiceDescriptor existing = services.Single(d => d.ServiceType == typeof(IWeatherAggregatorFactory));
                services.Remove(existing);

                services.AddSingleton<IWeatherAggregatorFactory>(sp =>
                {
                    IWeatherAggregatorFactory inner = existing switch
                    {
                        { ImplementationInstance: IWeatherAggregatorFactory instance } => instance,
                        { ImplementationFactory: not null } => (IWeatherAggregatorFactory)existing.ImplementationFactory(sp),
                        { ImplementationType: not null } => (IWeatherAggregatorFactory)ActivatorUtilities.CreateInstance(sp, existing.ImplementationType),
                        _ => throw new InvalidOperationException("Expected an existing IWeatherAggregatorFactory registration."),
                    };

                    return new CountingAggregatorFactory(inner, createCounter);
                });
            });
        });

        using HttpClient client = customFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate");
        request.Content = new StringContent(
            JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
            Encoding.UTF8,
            "application/x-ndjson");
        request.Headers.Add("X-Api-Key", "invalid-key");

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);

        using var metricsRequest = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate/metrics");
        metricsRequest.Content = new StringContent(
            JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
            Encoding.UTF8,
            "application/x-ndjson");
        metricsRequest.Headers.Add("X-Api-Key", "invalid-key");

        using HttpResponseMessage metricsResponse = await client.SendAsync(metricsRequest);
        Assert.AreEqual(HttpStatusCode.Unauthorized, metricsResponse.StatusCode);
        Assert.AreEqual(0, createCounter.Count);
    }

    [TestMethod(DisplayName = "Short-circuits with 401 immediately on unauthorized 10 GB Content-Length request before reading body bytes.")]
    public async Task UnauthorizedTenGigabyteHeaderOnlyRequest_Returns401ImmediatelyWithoutReadingBody()
    {
        await using var factory = new WsasWebApplicationFactory();
        factory.UseKestrel(0);
        factory.StartServer();

        Uri baseAddress = factory.ClientOptions.BaseAddress;

        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(baseAddress.Host, baseAddress.Port);
        await using System.Net.Sockets.NetworkStream stream = tcp.GetStream();

        string headersOnly =
            $"POST /api/weather/aggregate HTTP/1.1\r\n" +
            $"Host: {baseAddress.Authority}\r\n" +
            $"X-Api-Key: invalid-key\r\n" +
            $"Content-Type: application/x-ndjson\r\n" +
            $"Content-Length: 10737418240\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(headersOnly));
        await stream.FlushAsync();

        using var reader = new StreamReader(stream, Encoding.UTF8);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string? statusLine = await reader.ReadLineAsync(cts.Token);

        Assert.IsNotNull(statusLine);
        Assert.StartsWith("HTTP/1.1 401", statusLine);
    }

    [TestMethod(DisplayName = "Accepts custom configured authentication header and rejects default X-Api-Key header with 401.")]
    public async Task CustomHeaderName_AcceptsConfiguredHeaderAndRejectsDefault()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Authentication:HeaderName"] = "X-Custom-Wsas-Key",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        using HttpClient client = factory.CreateClient();

        using var defaultHeaderReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        defaultHeaderReq.Headers.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);
        using HttpResponseMessage defaultHeaderResp = await client.SendAsync(defaultHeaderReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, defaultHeaderResp.StatusCode);

        using var customHeaderReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        customHeaderReq.Headers.Add("X-Custom-Wsas-Key", WsasWebApplicationFactory.DefaultTestApiKey);
        using HttpResponseMessage customHeaderResp = await client.SendAsync(customHeaderReq);
        Assert.AreEqual(HttpStatusCode.OK, customHeaderResp.StatusCode);
    }

    [TestMethod(DisplayName = "Fails startup fast when Authentication:HeaderName is explicitly blank.")]
    public void ServiceStartup_FailsFastWhenHeaderNameIsBlank()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Authentication:HeaderName"] = "   ",
        };
        var loggerProvider = new ExceptionCapturingLoggerProvider();

        using var baseFactory = new WsasWebApplicationFactory(overrides);
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider)); });

        bool threwValidation = false;
        try
        {
            using HttpClient _ = factory.CreateClient();
        }
        catch (OptionsValidationException)
        {
            threwValidation = true;
        }
        catch (ObjectDisposedException)
        {
            // WebApplicationFactory may surface ObjectDisposedException after logging startup validation failure.
        }

        if (!threwValidation)
        {
            Assert.Contains(
                e => e is OptionsValidationException,
                loggerProvider.LoggedExceptions,
                "Expected Host to log OptionsValidationException for blank HeaderName.");
        }
    }
}
