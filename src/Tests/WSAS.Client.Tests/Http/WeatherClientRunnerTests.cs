using System.Net;
using System.Text;
using WSAS.Client.Cli;
using WSAS.Client.Configuration;
using WSAS.Client.Http;


namespace WSAS.Client.Tests.Http;

[TestClass]
public sealed class WeatherClientRunnerTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        $"wsas-client-run-{Guid.NewGuid():N}");

    public WeatherClientRunnerTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [TestMethod(DisplayName = "Streams generated JSONL with API key header and writes identical output to stdout and file.")]
    public async Task RunAsync_SuccessResponse_SendsHeaderAndTeesOutput()
    {
        const string expectedOutput = "{\"stationName\":\"Hamburg\",\"min\":12.0,\"mean\":23.1,\"max\":34.2}\n";
        string outputFile = Path.Combine(_tempDir, "nested", "results.jsonl");

        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            Assert.IsTrue(request.Headers.TryGetValues("X-Custom-Key", out IEnumerable<string>? values));
            Assert.AreEqual("my-api-key", values!.Single());
            Assert.IsNotNull(request.Content);
            Assert.IsTrue(request.Content.Headers.TryGetValues("Content-Type", out _));

            string uploaded = await request.Content.ReadAsStringAsync(ct);
            Assert.AreEqual(12, uploaded.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(expectedOutput, Encoding.UTF8, "application/x-ndjson")
            };
        });

        var options = new ClientOptions(
            new Uri("http://localhost:5000/api/weather/aggregate"),
            "my-api-key",
            "X-Custom-Key",
            Measurements: 12,
            OutputFilePath: outputFile,
            ChunkBytes: 512,
            Seed: 42,
            Timeout: Timeout.InfiniteTimeSpan);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, CancellationToken.None, handler);

        Assert.AreEqual(ExitCodes.Success, exitCode, stderr.ToString());
        Assert.AreEqual(expectedOutput, stdout.ToString());
        Assert.AreEqual(expectedOutput, await File.ReadAllTextAsync(outputFile));
        Assert.AreEqual(0, Directory.GetFiles(Path.GetDirectoryName(outputFile)!, "*.tmp").Length);
        Assert.AreEqual(string.Empty, stderr.ToString());
    }

    [TestMethod(DisplayName = "Reports ProblemDetails diagnostics to stderr without creating an output file on HTTP error.")]
    public async Task RunAsync_ErrorProblemDetailsResponse_WritesStderrAndReturnsRuntimeError()
    {
        string outputFile = Path.Combine(_tempDir, "error-results.jsonl");
        const string problemJson =
            """{"title":"Bad Request","status":400,"detail":"Invalid temperature.","errorCode":"InvalidTemperature","lineNumber":7,"correlationId":"corr-12"}""";

        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(problemJson, Encoding.UTF8, "application/problem+json")
        }));

        var options = new ClientOptions(
            new Uri("http://localhost:5000/api/weather/aggregate"),
            "my-api-key",
            "X-Api-Key",
            Measurements: 5,
            OutputFilePath: outputFile,
            ChunkBytes: 512,
            Seed: 1,
            Timeout: Timeout.InfiniteTimeSpan);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, CancellationToken.None, handler);

        Assert.AreEqual(ExitCodes.RuntimeError, exitCode);
        Assert.AreEqual(string.Empty, stdout.ToString());
        Assert.IsFalse(File.Exists(outputFile));
        Assert.AreEqual(0, Directory.GetFiles(_tempDir, "*.tmp").Length);

        string errText = stderr.ToString();
        Assert.Contains("400", errText);
        Assert.Contains("InvalidTemperature", errText);
        Assert.Contains("line=7", errText);
        Assert.Contains("corr-12", errText);
    }

    [TestMethod(DisplayName = "Aborts streaming cleanly, deletes temporary output files, and returns exit code 130 when canceled.")]
    public async Task RunAsync_CanceledMidStream_CleansUpTempFileAndReturns130()
    {
        string outputFile = Path.Combine(_tempDir, "canceled-results.jsonl");
        using var cts = new CancellationTokenSource();

        var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            await using Stream reqStream = await request.Content!.ReadAsStreamAsync(ct);
            byte[] buf = new byte[128];
            _ = await reqStream.ReadAsync(buf, ct);
            cts.Cancel();
            _ = await reqStream.ReadAsync(buf, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var options = new ClientOptions(
            new Uri("http://localhost:5000/api/weather/aggregate"),
            "my-api-key",
            "X-Api-Key",
            Measurements: 10_000,
            OutputFilePath: outputFile,
            ChunkBytes: 512,
            Seed: 1,
            Timeout: Timeout.InfiniteTimeSpan);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, cts.Token, handler);

        Assert.AreEqual(ExitCodes.Canceled, exitCode);
        Assert.IsFalse(File.Exists(outputFile));
        Assert.AreEqual(0, Directory.GetFiles(_tempDir, "*.tmp").Length);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
