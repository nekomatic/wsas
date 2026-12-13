using System.Net;
using System.Text;
using WSAS.Client.Cli;
using WSAS.Client.Configuration;
using WSAS.Client.Http;
using WSAS.Client.Tests.Infrastructure;

namespace WSAS.Client.Tests.Http;

// Intentionally uses InMemoryClientFileSystem instead of the real OS filesystem to avoid leaving artifacts on disk
// that are not automatically torn down (unlike regular CI/build pipelines where the filesystem is ephemeral), and to
// keep unit tests deterministic—even though real disk tests would additionally exercise OS file locks (FileShare.None),
// permissions, and File.Move overwrite atomicity (covered by SystemClientFileSystem and end-to-end client runs).
[TestClass]
public sealed class WeatherClientRunnerTests
{
    private const string VirtualRoot = "virtual-client-run";

    [TestMethod(DisplayName = "Streams generated JSONL with API key header and writes identical output to stdout and file.")]
    public async Task RunAsync_SuccessResponse_SendsHeaderAndTeesOutput()
    {
        const string expectedOutput = "{\"stationName\":\"Hamburg\",\"min\":12.0,\"mean\":23.1,\"max\":34.2}\n";
        string outputDir = Path.Combine(VirtualRoot, "nested");
        string outputFile = Path.Combine(outputDir, "results.jsonl");
        var fs = new InMemoryClientFileSystem();

        using var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            Assert.AreEqual("my-api-key", request.Headers.GetValues("X-Custom-Key").Single());
            Assert.IsNotNull(request.Content);
            Assert.IsTrue(request.Content.Headers.TryGetValues("Content-Type", out _));

            string uploaded = await request.Content.ReadAsStringAsync(ct);
            Assert.HasCount(12, uploaded.Split('\n', StringSplitOptions.RemoveEmptyEntries));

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

        await using var stdout = new StringWriter();
        await using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, CancellationToken.None, handler, fs);

        Assert.AreEqual(ExitCodes.Success, exitCode, stderr.ToString());
        Assert.AreEqual(expectedOutput, stdout.ToString());
        Assert.AreEqual(expectedOutput, fs.ReadAllText(outputFile));
        Assert.Contains(Path.GetFullPath(outputDir), fs.Directories);
        Assert.IsEmpty(fs.FindFilesByExtension(".tmp"));
        string errText = stderr.ToString();
        Assert.Contains("Round-trip time:", errText);
        Assert.Contains("12 measurements", errText);
    }

    [TestMethod(DisplayName = "Reports ProblemDetails diagnostics to stderr without creating an output file on HTTP error.")]
    public async Task RunAsync_ErrorProblemDetailsResponse_WritesStderrAndReturnsRuntimeError()
    {
        string outputFile = Path.Combine(VirtualRoot, "error-results.jsonl");
        var fs = new InMemoryClientFileSystem();
        const string problemJson =
            """{"title":"Bad Request","status":400,"detail":"Invalid temperature.","errorCode":"InvalidTemperature","lineNumber":7,"correlationId":"corr-12"}""";

        using var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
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

        await using var stdout = new StringWriter();
        await using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, CancellationToken.None, handler, fs);

        Assert.AreEqual(ExitCodes.RuntimeError, exitCode);
        Assert.AreEqual(string.Empty, stdout.ToString());
        Assert.IsFalse(fs.FileExists(outputFile));
        Assert.IsEmpty(fs.FindFilesByExtension(".tmp"));
        Assert.HasCount(1, fs.DeletedFiles);

        string errText = stderr.ToString();
        Assert.Contains("400", errText);
        Assert.Contains("InvalidTemperature", errText);
        Assert.Contains("line=7", errText);
        Assert.Contains("corr-12", errText);
        Assert.DoesNotContain("Round-trip time:", errText);
    }

    [TestMethod(DisplayName = "Aborts streaming cleanly, deletes temporary output files, and returns exit code 130 when canceled.")]
    public async Task RunAsync_CanceledMidStream_CleansUpTempFileAndReturns130()
    {
        string outputFile = Path.Combine(VirtualRoot, "canceled-results.jsonl");
        var fs = new InMemoryClientFileSystem();
        using var cts = new CancellationTokenSource();

        using var handler = new StubHttpMessageHandler(async (request, ct) =>
        {
            await using Stream reqStream = await request.Content!.ReadAsStreamAsync(ct);
            byte[] buf = new byte[128];
            _ = await reqStream.ReadAsync(buf, ct);
            // WeatherClientRunner.RunAsync awaits the handler to completion before cts is disposed.
            // ReSharper disable once AccessToDisposedClosure
            await cts.CancelAsync();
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

        await using var stdout = new StringWriter();
        await using var stderr = new StringWriter();

        int exitCode = await WeatherClientRunner.RunAsync(options, stdout, stderr, cts.Token, handler, fs);

        Assert.AreEqual(ExitCodes.Canceled, exitCode);
        Assert.IsFalse(fs.FileExists(outputFile));
        Assert.IsEmpty(fs.FindFilesByExtension(".tmp"));
        Assert.HasCount(1, fs.DeletedFiles);
        Assert.DoesNotContain("Round-trip time:", stderr.ToString());
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
