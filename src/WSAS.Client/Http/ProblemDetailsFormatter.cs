using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using WSAS.Client.Configuration;


namespace WSAS.Client.Http;

internal static class ProblemDetailsFormatter
{
    private const int MaxErrorBodyBytes = 16_384;

    public static async Task<string> ReadAndFormatAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        int statusCode = (int)response.StatusCode;
        string header = $"HTTP {statusCode} ({response.ReasonPhrase ?? response.StatusCode.ToString()})";

        byte[] bodyBytes = await ReadBoundedBytesAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (bodyBytes.Length == 0)
            return header;

        MediaTypeHeaderValue? contentType = response.Content.Headers.ContentType;
        if (IsJsonMediaType(contentType?.MediaType))
        {
            try
            {
                ProblemDetailsDto? problem = JsonSerializer.Deserialize(
                    bodyBytes,
                    ClientConfigJsonContext.Default.ProblemDetailsDto);
                if (problem is not null)
                    return FormatProblem(header, problem);
            }
            catch (JsonException)
            {
                // Fall back to raw UTF-8 preview below when error payload is malformed JSON.
            }
        }

        string preview = Encoding.UTF8.GetString(bodyBytes).Trim();
        return string.IsNullOrEmpty(preview) ? header : $"{header}: {preview}";
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var memory = new MemoryStream();
        byte[] scratch = new byte[2_048];

        while (memory.Length < MaxErrorBodyBytes)
        {
            int toRead = Math.Min(scratch.Length, MaxErrorBodyBytes - (int)memory.Length);
            int read = await stream.ReadAsync(scratch.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                break;

            memory.Write(scratch, 0, read);
        }

        return memory.ToArray();
    }

    private static bool IsJsonMediaType(string? mediaType) =>
        mediaType is not null &&
        (mediaType.Equals("application/problem+json", StringComparison.OrdinalIgnoreCase) ||
         mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase));

    private static string FormatProblem(string header, ProblemDetailsDto problem)
    {
        var sb = new StringBuilder(header);

        if (!string.IsNullOrWhiteSpace(problem.Title))
            sb.Append(" - ").Append(problem.Title);
        if (!string.IsNullOrWhiteSpace(problem.ErrorCode))
            sb.Append(" [code=").Append(problem.ErrorCode).Append(']');
        if (problem.LineNumber.HasValue)
            sb.Append(" [line=").Append(problem.LineNumber.Value).Append(']');
        if (!string.IsNullOrWhiteSpace(problem.Detail))
            sb.Append(": ").Append(problem.Detail);
        if (!string.IsNullOrWhiteSpace(problem.CorrelationId))
            sb.Append(" (correlationId=").Append(problem.CorrelationId).Append(')');

        return sb.ToString();
    }
}
