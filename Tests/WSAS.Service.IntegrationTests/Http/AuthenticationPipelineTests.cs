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
    private sealed class CountingAggregatorFactory : IWeatherAggregatorFactory
    {
        private readonly IWeatherAggregatorFactory _inner;
        public int CreateCount => _createCount;
        private int _createCount;

        public CountingAggregatorFactory(IWeatherAggregatorFactory inner)
        {
            _inner = inner;
        }

        public IWeatherAggregator Create()
        {
            Interlocked.Increment(ref _createCount);
            return _inner.Create();
        }

        public IWeatherAggregator Create(string correlationId)
        {
            Interlocked.Increment(ref _createCount);
            return _inner.Create(correlationId);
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
        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }

    [TestMethod(DisplayName = "Rejects missing, empty, invalid, and duplicate X-Api-Key headers with 401 ProblemDetails across all routes.")]
    public async Task Endpoints_Return401ForInvalidAuthentication()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();

        // Missing header on GET /health
        using HttpResponseMessage healthNoKey = await client.GetAsync("/health");
        Assert.AreEqual(HttpStatusCode.Unauthorized, healthNoKey.StatusCode);
        Assert.IsTrue(healthNoKey.Headers.WwwAuthenticate.Any(h => h.Scheme == "ApiKey"));
        Assert.IsTrue(healthNoKey.Headers.ConnectionClose == true);

        // Missing header on POST /api/weather/aggregate
        using var noKeyReq = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate")
        {
            Content = new StringContent(
                JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
                Encoding.UTF8,
                "application/x-ndjson"),
        };
        using HttpResponseMessage noKeyResp = await client.SendAsync(noKeyReq);
        Assert.AreEqual(HttpStatusCode.Unauthorized, noKeyResp.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await noKeyResp.Content.ReadAsStringAsync());
        Assert.AreEqual(401, doc.RootElement.GetProperty("status").GetInt32());

        // Wrong key
        using var wrongKeyReq = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate")
        {
            Content = new StringContent(
                JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
                Encoding.UTF8,
                "application/x-ndjson"),
        };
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
        CountingAggregatorFactory? countingFactory = null;

        await using var factory = new WsasWebApplicationFactory();
        using var customFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                ServiceDescriptor? existing = services.FirstOrDefault(
                    d => d.ServiceType == typeof(IWeatherAggregatorFactory));
                if (existing is not null)
                {
                    services.Remove(existing);
                }

                services.AddSingleton<IWeatherAggregatorFactory>(sp =>
                {
                    IWeatherAggregatorFactory inner = existing switch
                    {
                        { ImplementationInstance: IWeatherAggregatorFactory instance } => instance,
                        { ImplementationFactory: not null } => (IWeatherAggregatorFactory)existing.ImplementationFactory(sp),
                        { ImplementationType: not null } => (IWeatherAggregatorFactory)ActivatorUtilities.CreateInstance(sp, existing.ImplementationType),
                        _ => throw new InvalidOperationException("Expected an existing IWeatherAggregatorFactory registration."),
                    };

                    countingFactory = new CountingAggregatorFactory(inner);
                    return countingFactory;
                });
            });
        });

        using HttpClient client = customFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/weather/aggregate")
        {
            Content = new StringContent(
                JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0),
                Encoding.UTF8,
                "application/x-ndjson"),
        };
        request.Headers.Add("X-Api-Key", "invalid-key");

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.AreEqual(0, countingFactory?.CreateCount ?? 0);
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
        StringAssert.StartsWith(statusLine, "HTTP/1.1 401");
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
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider));
        });

        Exception? thrown = null;
        try
        {
            using HttpClient _ = factory.CreateClient();
            Assert.Fail("Expected startup to fail with OptionsValidationException for blank HeaderName.");
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        if (thrown is OptionsValidationException)
        {
            return;
        }

        Assert.IsInstanceOfType<ObjectDisposedException>(thrown, $"Unexpected startup exception: {thrown}");
        Assert.IsTrue(
            loggerProvider.LoggedExceptions.Any(e => e is OptionsValidationException),
            "Expected Host to log OptionsValidationException for blank HeaderName.");
    }
}
