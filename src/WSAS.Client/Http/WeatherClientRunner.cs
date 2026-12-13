using System.Diagnostics;
using System.Globalization;
using WSAS.Client.Cli;
using WSAS.Client.Configuration;
using WSAS.Client.Data;
using WSAS.Client.IO;

namespace WSAS.Client.Http;

internal static class WeatherClientRunner
{
    public static async Task<int> RunAsync(
        ClientOptions options,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        HttpMessageHandler? messageHandler = null,
        IClientFileSystem? fileSystem = null)
    {
        if (!BakedStationsLoader.TryLoad(out string[] stations, out string? stationError))
        {
            await stderr.WriteLineAsync(stationError);
            return ExitCodes.RuntimeError;
        }

        ResponseTeeWriter? teeWriter = null;
        try
        {
            teeWriter = ResponseTeeWriter.Open(options.OutputFilePath, fileSystem);

            Random random = options.Seed.HasValue ? new Random(options.Seed.Value) : Random.Shared;
            var generator = new RandomMeasurementStreamGenerator(stations, options.Measurements, random);

            using HttpClient httpClient = CreateHttpClient(options.Timeout, messageHandler);
            using var content = new JsonlStreamingHttpContent(generator, options.ChunkBytes);
            using var request = new HttpRequestMessage(HttpMethod.Post, options.EndpointUri);
            request.Content = content;
            request.Headers.TryAddWithoutValidation(options.ApiKeyHeader, options.ApiKey);

            long roundTripStart = Stopwatch.GetTimestamp();
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                string errorSummary = await ProblemDetailsFormatter
                    .ReadAndFormatAsync(response, cancellationToken)
                    .ConfigureAwait(false);
                await stderr.WriteLineAsync(errorSummary);
                return ExitCodes.RuntimeError;
            }

            await using Stream responseStream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await teeWriter.CopyResponseAsync(responseStream, stdout, cancellationToken).ConfigureAwait(false);

            double roundTripMs = Stopwatch.GetElapsedTime(roundTripStart).TotalMilliseconds;
            await stderr.WriteLineAsync(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Round-trip time: {roundTripMs:F3} ms ({options.Measurements} measurements)"))
                .ConfigureAwait(false);

            return ExitCodes.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await stderr.WriteLineAsync("Operation canceled.");
            return ExitCodes.Canceled;
        }
        catch (OperationCanceledException)
        {
            await stderr.WriteLineAsync($"Request timed out after {options.Timeout.TotalSeconds:0.#}s.");
            return ExitCodes.RuntimeError;
        }
        catch (HttpRequestException ex)
        {
            await stderr.WriteLineAsync($"HTTP transport error connecting to '{options.EndpointUri}': {ex.Message}");
            return ExitCodes.RuntimeError;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await stderr.WriteLineAsync($"I/O error writing output: {ex.Message}");
            return ExitCodes.RuntimeError;
        }
        finally
        {
            if (teeWriter is not null)
                await teeWriter.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout, HttpMessageHandler? messageHandler)
    {
        HttpClient client = messageHandler is not null
            ? new HttpClient(messageHandler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, disposeHandler: true);

        client.Timeout = timeout;
        return client;
    }
}
