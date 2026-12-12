using System.Net;
using System.Net.Sockets;
using System.Text;
using WSAS.Service.IntegrationTests.Infrastructure;

namespace WSAS.Service.IntegrationTests.Kestrel;

[TestClass]
public sealed class KestrelStreamingBoundaryTests
{
    private sealed class LargeChunkedJsonlContent : HttpContent
    {
        private readonly long _targetBytes;
        private readonly byte[] _recordHamburg = "{\"stationName\":\"hamburg\",\"temperature\":10.0}\n"u8.ToArray();
        private readonly byte[] _recordBerlin = "{\"stationName\":\"BERLIN\",\"temperature\":-20.0}\n"u8.ToArray();

        public LargeChunkedJsonlContent(long targetBytes)
        {
            _targetBytes = targetBytes;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] buffer = new byte[65_536];
            long totalWritten = 0;
            bool toggle = false;

            while (totalWritten < _targetBytes)
            {
                int offset = 0;
                while (totalWritten + offset < _targetBytes)
                {
                    byte[] next = toggle ? _recordBerlin : _recordHamburg;
                    if (offset + next.Length > buffer.Length)
                    {
                        break;
                    }

                    Buffer.BlockCopy(next, 0, buffer, offset, next.Length);
                    offset += next.Length;
                    toggle = !toggle;
                }

                await stream.WriteAsync(buffer.AsMemory(0, offset)).ConfigureAwait(false);
                totalWritten += offset;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }
    }

    [TestMethod(DisplayName = "Real Kestrel over loopback TCP accepts chunked JSONL streams exceeding 30 MB default limit.")]
    public async Task Kestrel_StreamExceeding30Mb_SucceedsOverLoopbackTcp()
    {
        await using var factory = new WsasWebApplicationFactory();
        factory.UseKestrel(0);
        factory.StartServer();

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);
        client.Timeout = TimeSpan.FromMinutes(2);

        const long thirtyFiveMegabytes = 35L * 1024 * 1024;
        using var content = new LargeChunkedJsonlContent(thirtyFiveMegabytes);

        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", content);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        string[] lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        string[] expected =
        [
            "{\"stationName\":\"Berlin\",\"min\":-20.0,\"mean\":-20.0,\"max\":-20.0}",
            "{\"stationName\":\"Hamburg\",\"min\":10.0,\"mean\":10.0,\"max\":10.0}",
        ];
        CollectionAssert.AreEqual(expected, lines);
    }

    [TestMethod(DisplayName = "Real Kestrel recovers cleanly after a client aborts a TCP upload mid-stream.")]
    public async Task Kestrel_MidStreamClientDisconnect_DoesNotAffectSubsequentRequests()
    {
        await using var factory = new WsasWebApplicationFactory();
        factory.UseKestrel(0);
        factory.StartServer();

        Uri baseAddress = factory.ClientOptions.BaseAddress;

        using (var tcp = new TcpClient())
        {
            await tcp.ConnectAsync(baseAddress.Host, baseAddress.Port);
            await using NetworkStream stream = tcp.GetStream();

            string partialHttpRequest =
                $"POST /api/weather/aggregate HTTP/1.1\r\n" +
                $"Host: {baseAddress.Authority}\r\n" +
                $"X-Api-Key: {WsasWebApplicationFactory.DefaultTestApiKey}\r\n" +
                $"Transfer-Encoding: chunked\r\n\r\n" +
                $"2C\r\n{{\"stationName\":\"Hamburg\",\"temperature\":12.0}}\n\r\n";

            byte[] bytes = Encoding.ASCII.GetBytes(partialHttpRequest);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
            tcp.LingerState = new LingerOption(true, 0);
        }

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using HttpResponseMessage followUp = await client.PostAsync(
            "/api/weather/aggregate",
            new StringContent("{\"stationName\":\"oslo\",\"temperature\":-5.0}\n", Encoding.UTF8, "application/x-ndjson"));

        Assert.AreEqual(HttpStatusCode.OK, followUp.StatusCode);
        Assert.AreEqual("{\"stationName\":\"Oslo\",\"min\":-5.0,\"mean\":-5.0,\"max\":-5.0}\n",
            await followUp.Content.ReadAsStringAsync());
    }

    [TestMethod(DisplayName = "Real Kestrel rejects requests exceeding configured Wsas:Streaming:MaxRequestBodyBytes with 413.")]
    public async Task Kestrel_StreamExceedingConfiguredMaxRequestBodyBytes_Returns413()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Streaming:MaxRequestBodyBytes"] = "256",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        factory.UseKestrel(0);
        factory.StartServer();

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", WsasWebApplicationFactory.DefaultTestApiKey);

        using var content = new LargeChunkedJsonlContent(1_024);
        using HttpResponseMessage response = await client.PostAsync("/api/weather/aggregate", content);

        Assert.AreEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [TestMethod(DisplayName = "Real Kestrel terminates a stalled chunked body below configured MinRequestBodyDataRate.")]
    public async Task Kestrel_StalledRequestBodyBelowMinDataRate_TimesOut()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Wsas:Streaming:MinRequestBodyBytesPerSecond"] = "10000",
            ["Wsas:Streaming:MinRequestBodyGracePeriodSeconds"] = "2",
        };

        await using var factory = new WsasWebApplicationFactory(overrides);
        factory.UseKestrel(0);
        factory.StartServer();

        Uri baseAddress = factory.ClientOptions.BaseAddress;

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(baseAddress.Host, baseAddress.Port);
        await using NetworkStream stream = tcp.GetStream();

        const string chunkPayload = "{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n";
        int chunkSize = Encoding.ASCII.GetByteCount(chunkPayload);
        string partialChunkedRequest =
            $"POST /api/weather/aggregate HTTP/1.1\r\n" +
            $"Host: {baseAddress.Authority}\r\n" +
            $"X-Api-Key: {WsasWebApplicationFactory.DefaultTestApiKey}\r\n" +
            $"Transfer-Encoding: chunked\r\n\r\n" +
            $"{chunkSize:X}\r\n{chunkPayload}\r\n";

        byte[] requestBytes = Encoding.ASCII.GetBytes(partialChunkedRequest);
        await stream.WriteAsync(requestBytes);
        await stream.FlushAsync();

        // Kestrel enforces the 2s grace period + rate window and responds 408 Request Timeout or closes the socket.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        byte[] responseBuffer = new byte[1024];
        int bytesRead = await stream.ReadAsync(responseBuffer, cts.Token);
        string responseText = bytesRead > 0 ? Encoding.ASCII.GetString(responseBuffer, 0, bytesRead) : string.Empty;

        Assert.IsTrue(
            bytesRead == 0 || responseText.StartsWith("HTTP/1.1 408", StringComparison.Ordinal),
            $"Expected Kestrel timeout (408 or socket close), got: '{responseText}'.");
    }
}
