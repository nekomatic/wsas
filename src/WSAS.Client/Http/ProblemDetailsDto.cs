using System.Text.Json.Serialization;

namespace WSAS.Client.Http;

internal sealed class ProblemDetailsDto
{
    public string? Title { get; set; }
    public int? Status { get; set; }
    public string? Detail { get; set; }

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("lineNumber")]
    public long? LineNumber { get; set; }

    [JsonPropertyName("correlationId")]
    public string? CorrelationId { get; set; }
}
