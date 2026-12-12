using System.Net;
using System.Text;
using System.Text.Json;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Http;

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

    [TestMethod(DisplayName = "POST aggregate streams Content-Length JSONL and returns sorted Camel Case JSONL results.")]
    public async Task Aggregate_ContentLength_ReturnsSortedCamelCaseJsonl()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string input = string.Join('\n',
            "{\"stationName\":\"rio de janeiro\",\"temperature\":25.5}",
            "{\"stationName\":\"st. john's\",\"temperature\":-2.0}",
            "{\"stationName\":\"HAMBURG\",\"temperature\":12.0}",
            "{\"stationName\":\"ST. JOHN'S\",\"temperature\":4.0}",
            "{\"stationName\":\"hamburg\",\"temperature\":34.2}") + "\n";

        using var content = new StringContent(input, Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", content);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.AreEqual("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        string[] lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        string[] expected =
        [
            "{\"stationName\":\"Hamburg\",\"min\":12.0,\"mean\":23.1,\"max\":34.2}",
            "{\"stationName\":\"Rio De Janeiro\",\"min\":25.5,\"mean\":25.5,\"max\":25.5}",
            "{\"stationName\":\"St. John's\",\"min\":-2.0,\"mean\":1.0,\"max\":4.0}",
        ];
        CollectionAssert.AreEqual(expected, lines);
    }

    [TestMethod(DisplayName = "POST aggregate handles chunked transfer encoding with small arbitrary splits and no trailing newline.")]
    public async Task Aggregate_ChunkedWithoutTrailingNewline_ReturnsExpectedJsonl()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        byte[] utf8Payload = Encoding.UTF8.GetBytes(
            "{\"stationName\":\"reykjavík\",\"temperature\":-1.5}\n" +
            "{\"stationName\":\"REYKJAVÍK\",\"temperature\":2.5}");

        using var chunked = new ChunkedPushContent(utf8Payload, chunkSize: 7);
        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", chunked);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.AreEqual("{\"stationName\":\"Reykjavík\",\"min\":-1.5,\"mean\":0.5,\"max\":2.5}\n", body);
    }

    [TestMethod(DisplayName = "POST aggregate returns 200 OK with empty response body for empty or EOL-only streams.")]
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

    [TestMethod(DisplayName = "POST aggregate returns 400 ProblemDetails with lineNumber on malformed JSON or invalid temperature.")]
    public async Task Aggregate_InvalidRecord_Returns400ProblemDetails()
    {
        await using var factory = new WsasWebApplicationFactory();
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        string payload =
            "{\"stationName\":\"Hamburg\",\"temperature\":10.0}\n" +
            "{\"stationName\":\"Hamburg\",\"temperature\":10}\n";

        using HttpResponseMessage response = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.AreEqual("InvalidTemperature", doc.RootElement.GetProperty("errorCode").GetString());
        Assert.AreEqual(2L, doc.RootElement.GetProperty("lineNumber").GetInt64());
    }

    [TestMethod(DisplayName = "POST aggregate returns 413 when line exceeds MaxLineBytes and 422 when unique stations exceed MaxUniqueStations.")]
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

        string tooLongLine = $"{{\"stationName\":\"{new string('S', 110)}\",\"temperature\":1.0}}\n";
        using HttpResponseMessage tooLongResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(tooLongLine, Encoding.UTF8, "application/x-ndjson"));
        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, tooLongResp.StatusCode);

        string tooManyStations =
            "{\"stationName\":\"A\",\"temperature\":1.0}\n" +
            "{\"stationName\":\"B\",\"temperature\":2.0}\n" +
            "{\"stationName\":\"C\",\"temperature\":3.0}\n";
        using HttpResponseMessage capacityResp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent(tooManyStations, Encoding.UTF8, "application/x-ndjson"));
        Assert.AreEqual(HttpStatusCode.UnprocessableEntity, capacityResp.StatusCode);
    }

    [TestMethod(DisplayName = "Concurrent HTTP POST requests execute in complete isolation without cross-request corruption.")]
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
            string payload = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{{\"stationName\":\"{station.ToLowerInvariant()}\",\"temperature\":{t1:F1}}}\n{{\"stationName\":\"{station.ToUpperInvariant()}\",\"temperature\":{t2:F1}}}\n");

            using HttpResponseMessage response = await client.PostAsync(
                "/api/weather/aggregate",
                new StringContent(payload, Encoding.UTF8, "application/x-ndjson"));

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            string body = await response.Content.ReadAsStringAsync();
            string expected = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{{\"stationName\":\"{station}\",\"min\":{t1:F1},\"mean\":0.0,\"max\":{t2:F1}}}\n");
            Assert.AreEqual(expected, body);
        }).ToArray();

        await Task.WhenAll(tasks);
    }
}
