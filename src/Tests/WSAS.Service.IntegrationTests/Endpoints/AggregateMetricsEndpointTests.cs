using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Endpoints;

[TestClass]
public sealed class AggregateMetricsEndpointTests
{
    [TestMethod(DisplayName = "Rejects unauthenticated requests to /api/weather/aggregate/metrics with 401.")]
    public async Task AggregateWithMetrics_MissingApiKey_Returns401()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate/metrics",
            new StringContent(JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 12.0), Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod(DisplayName = "Streams sorted station JSONL plus trailing metrics line and emits correlated metric logs on /api/weather/aggregate/metrics.")]
    public async Task AggregateWithMetrics_ValidPayload_ReturnsStationsPlusTrailingMetricsAndLogs()
    {
        var provider = new RecordingLoggerProvider();

        await using var baseFactory = new WsasWebApplicationFactory(environmentName: "Production");
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(provider)); });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string input = JsonlPayloadBuilder.Measurements(
        [
            (BakedStations.RioDeJaneiroLower, 25.5),
            (BakedStations.StJohnsLower, -2.0),
            (BakedStations.HamburgUpper, 12.0),
            (BakedStations.StJohnsUpper, 4.0),
            (BakedStations.HamburgLower, 34.2),
        ]);

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate/metrics",
            new StringContent(input, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        string[] lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(4, lines);
        Assert.AreEqual(JsonlPayloadBuilder.Aggregate("Hamburg", 12.0, 23.1, 34.2), lines[0]);
        Assert.AreEqual(JsonlPayloadBuilder.Aggregate("Rio De Janeiro", 25.5, 25.5, 25.5), lines[1]);
        Assert.AreEqual(JsonlPayloadBuilder.Aggregate("St. John's", -2.0, 1.0, 4.0), lines[2]);

        using JsonDocument metricsDoc = JsonDocument.Parse(lines[3]);
        JsonElement metrics = metricsDoc.RootElement.GetProperty("metrics");
        string? correlationId = metrics.GetProperty("correlationId").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(correlationId));
        Assert.AreEqual(5L, metrics.GetProperty("recordsProcessed").GetInt64());
        Assert.AreEqual(3, metrics.GetProperty("uniqueStations").GetInt32());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("payloadDeliveryMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("payloadWallMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("parseAndAccumulateMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("avgRecordNs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("responseGenerationMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("totalSessionMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("responseHandlingMs").GetDouble());
        Assert.IsGreaterThanOrEqualTo(0.0, metrics.GetProperty("totalRequestMs").GetDouble());

        var entries = provider.Entries.ToArray();
        var requestEntries = entries
            .Where(e => e.Message.Contains(correlationId, StringComparison.Ordinal))
            .ToArray();

        CollectionAssert.AreEqual(
            new[] { 2013, 1006, 2014, 1001, 1007, 1008, 2004, 2015 },
            requestEntries.Select(e => e.EventId).ToArray());
        Assert.AreEqual(LogLevel.Warning, requestEntries.Single(e => e.EventId == 1006).Level);
    }

    [TestMethod(DisplayName = "Returns only the trailing metrics JSONL line with zero counts for empty payloads on /api/weather/aggregate/metrics.")]
    public async Task AggregateWithMetrics_EmptyPayload_ReturnsZeroCountMetricsLine()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate/metrics",
            new ByteArrayContent([]));

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        string[] lines = (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(1, lines);

        using JsonDocument metricsDoc = JsonDocument.Parse(lines[0]);
        JsonElement metrics = metricsDoc.RootElement.GetProperty("metrics");
        Assert.AreEqual(0L, metrics.GetProperty("recordsProcessed").GetInt64());
        Assert.AreEqual(0, metrics.GetProperty("uniqueStations").GetInt32());
        Assert.AreEqual(0.0, metrics.GetProperty("avgRecordNs").GetDouble());
    }

    [TestMethod(DisplayName = "Returns 400 ProblemDetails without emitting metrics line or timing metric logs when /api/weather/aggregate/metrics receives malformed JSON.")]
    public async Task AggregateWithMetrics_MalformedJson_Returns400WithoutMetrics()
    {
        var provider = new RecordingLoggerProvider();

        await using var baseFactory = new WsasWebApplicationFactory(environmentName: "Production");
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(provider)); });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate/metrics",
            new StringContent("{bad}\n", Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("ParserMalformedJson", doc.RootElement.GetProperty("errorCode").GetString());

        var entries = provider.Entries.ToArray();
        Assert.IsTrue(entries.Any(e => e.EventId == 1006));
        Assert.IsFalse(entries.Any(e => e.EventId is 1007 or 1008 or 2014 or 2015));
    }

    [TestMethod(DisplayName = "Returns 413 RecordLimitExceeded without trailing metrics line or timing logs when /api/weather/aggregate/metrics exceeds MaxRecords.")]
    public async Task AggregateWithMetrics_ExceedingMaxRecords_Returns413WithoutMetrics()
    {
        var provider = new RecordingLoggerProvider();
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Core:MaxRecords"] = "2",
        };

        await using var baseFactory = new WsasWebApplicationFactory(overrides, environmentName: "Production");
        await using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder => { builder.ConfigureLogging(logging => logging.AddProvider(provider)); });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string payload = JsonlPayloadBuilder.Measurements(
        [
            (BakedStations.HamburgTitle, 10.0),
            (BakedStations.BerlinUpper, 20.0),
            (BakedStations.OsloLower, 30.0),
        ]);

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate/metrics",
            new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.IsTrue(response.Headers.ConnectionClose);

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("RecordLimitExceeded", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.AreEqual(3L, doc.RootElement.GetProperty("lineNumber").GetInt64());

        var entries = provider.Entries.ToArray();
        Assert.IsTrue(entries.Any(e => e.EventId == 1002 && e.Level == LogLevel.Warning));
        Assert.IsTrue(entries.Any(e => e.EventId == 2002 && e.Level == LogLevel.Warning));
        Assert.IsFalse(entries.Any(e => e.EventId is 1007 or 1008 or 2014 or 2015));
    }
}
