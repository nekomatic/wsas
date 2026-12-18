using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Endpoints;

[TestClass]
public sealed class WeatherAggregationEndpointTests
{
    private sealed class ChunkedPushContent : HttpContent
    {
        private readonly byte[] _payload;
        private readonly int _chunkSize;

        public ChunkedPushContent(byte[] payload, int chunkSize)
        {
            _payload = payload;
            _chunkSize = chunkSize;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            int offset = 0;
            while (offset < _payload.Length)
            {
                int count = Math.Min(_chunkSize, _payload.Length - offset);
                await stream.WriteAsync(_payload.AsMemory(offset, count)).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
                offset += count;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [TestMethod(DisplayName = "Streams Content-Length JSONL and returns sorted Camel Case JSONL results.")]
    public async Task Aggregate_ContentLength_ReturnsSortedCamelCaseJsonl()
    {
        await using var factory = new WsasWebApplicationFactory();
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

        using var content = new StringContent(input, Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", content);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        string[] lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        string[] expected =
        [
            JsonlPayloadBuilder.Aggregate("Hamburg", 12.0, 23.1, 34.2),
            JsonlPayloadBuilder.Aggregate("Rio De Janeiro", 25.5, 25.5, 25.5),
            JsonlPayloadBuilder.Aggregate("St. John's", -2.0, 1.0, 4.0),
        ];
        CollectionAssert.AreEqual(expected, lines);
    }

    [TestMethod(DisplayName = "Handles chunked transfer encoding with small arbitrary splits and no trailing newline.")]
    public async Task Aggregate_ChunkedWithoutTrailingNewline_ReturnsExpectedJsonl()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        byte[] utf8Payload = Encoding.UTF8.GetBytes(JsonlPayloadBuilder.Measurements(
            [
                (BakedStations.ReykjavikLower, -1.5),
                (BakedStations.ReykjavikUpper, 2.5),
            ],
            trailingNewline: false));

        using var chunked = new ChunkedPushContent(utf8Payload, chunkSize: 7);
        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", chunked);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual(JsonlPayloadBuilder.AggregateLine("Reykjavík", -1.5, 0.5, 2.5), body);
    }

    [TestMethod(DisplayName = "Returns 200 OK with empty response body when stream is empty or EOL-only.")]
    public async Task Aggregate_EmptyOrEolOnlyStream_ReturnsEmpty200()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using var emptyResp = await client.PostAsync("/api/weather/aggregate", new ByteArrayContent([]));
        Assert.AreEqual(HttpStatusCode.OK, emptyResp.StatusCode);
        Assert.AreEqual(string.Empty, await emptyResp.Content.ReadAsStringAsync());

        using var eolResp = await client.PostAsync("/api/weather/aggregate", new ByteArrayContent("\n\r\n\n"u8.ToArray()));
        Assert.AreEqual(HttpStatusCode.OK, eolResp.StatusCode);
        Assert.AreEqual(string.Empty, await eolResp.Content.ReadAsStringAsync());
    }

    [TestMethod(DisplayName = "Returns 400 ProblemDetails with lineNumber when JSON is malformed or temperature is invalid.")]
    public async Task Aggregate_InvalidRecord_Returns400ProblemDetails()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string payload =
            JsonlPayloadBuilder.MeasurementLine(BakedStations.HamburgTitle, 10.0) +
            "{\"stationName\":\"Hamburg\",\"temperature\":10}\n";

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.AreEqual("ParserInvalidTemperature", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.AreEqual(2L, doc.RootElement.GetProperty("lineNumber").GetInt64());
    }

    [TestMethod(DisplayName = "Returns 413 when line exceeds MaxLineBytes and 422 when unique stations exceed MaxUniqueStations.")]
    public async Task Aggregate_ConfiguredLimits_Return413And422()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Core:MaxLineBytes"] = "128",
            ["Wsas:Core:InitialCapacity"] = "2",
            ["Wsas:Core:MaxUniqueStations"] = "2",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string tooLongLine = JsonlPayloadBuilder.MeasurementLine(new string('S', 110), 1.0);
        using HttpResponseMessage tooLongResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(tooLongLine, Encoding.UTF8, "application/x-ndjson"));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, tooLongResp.StatusCode);

        string tooManyStations = JsonlPayloadBuilder.Measurements(
        [
            ("A", 1.0),
            ("B", 2.0),
            ("C", 3.0),
        ]);
        using HttpResponseMessage capacityResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(tooManyStations, Encoding.UTF8, "application/x-ndjson"));
        Assert.AreEqual(HttpStatusCode.UnprocessableEntity, capacityResp.StatusCode);
    }

    [TestMethod(DisplayName = "Executes concurrent HTTP POST requests in complete isolation without cross-request corruption.")]
    public async Task Aggregate_ConcurrentRequests_RemainIsolated()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        Task[] tasks = Enumerable.Range(0, 12).Select(async i =>
        {
            string station = $"Station_{i}";
            double t1 = -10.0 - i;
            double t2 = 10.0 + i;
            string payload = JsonlPayloadBuilder.Measurements(
            [
                (station.ToLowerInvariant(), t1),
                (station.ToUpperInvariant(), t2),
            ]);

            using HttpResponseMessage response = await client.PostAsync(
                "/api/weather/aggregate",
                new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            string body = await response.Content.ReadAsStringAsync();
            string expected = JsonlPayloadBuilder.AggregateLine(station, t1, 0.0, t2);
            Assert.AreEqual(expected, body);
        }).ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Accepts records up to MaxRecords with trailing EOL lines and rejects excess records with 413 ProblemDetails and warning logs.")]
    public async Task Aggregate_MaxRecordsBoundary_AcceptsExactLimitAndRejectsExcessWith413()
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

        string atLimitPayload = JsonlPayloadBuilder.Measurements(
        [
            (BakedStations.HamburgTitle, 10.0),
            (BakedStations.BerlinUpper, 20.0),
        ]) + "\n\r\n";

        using HttpResponseMessage okResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(atLimitPayload, Encoding.UTF8, "application/x-ndjson"));
        Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode);

        string overLimitPayload = JsonlPayloadBuilder.Measurements(
        [
            (BakedStations.HamburgTitle, 10.0),
            (BakedStations.BerlinUpper, 20.0),
            (BakedStations.OsloLower, 30.0),
        ]);

        using HttpResponseMessage overResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(overLimitPayload, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, overResp.StatusCode);
        Assert.IsTrue(overResp.Headers.ConnectionClose);

        using JsonDocument doc = JsonDocument.Parse(await overResp.Content.ReadAsStringAsync());
        Assert.AreEqual(413, doc.RootElement.GetProperty("status").GetInt32());
        Assert.AreEqual("RecordLimitExceeded", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.AreEqual(3L, doc.RootElement.GetProperty("lineNumber").GetInt64());
        string? correlationId = doc.RootElement.GetProperty("correlationId").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(correlationId));

        var reqLogs = provider.Entries
            .Where(e => e.Message.Contains(correlationId, StringComparison.Ordinal))
            .ToArray();
        Assert.IsTrue(reqLogs.Any(e => e.EventId == 1002 && e.Level == LogLevel.Warning && e.Message.Contains("RecordLimitExceeded")));
        Assert.IsTrue(reqLogs.Any(e => e.EventId == 2002 && e.Level == LogLevel.Warning && e.Message.Contains("RecordLimitExceeded")));
    }
}
