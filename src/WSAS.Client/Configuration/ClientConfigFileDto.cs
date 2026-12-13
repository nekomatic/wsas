using System.Text.Json.Serialization;

namespace WSAS.Client.Configuration;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class ClientConfigFileDto
{
    public string? Url { get; set; }
    public string? ApiKey { get; set; }
    public string? ApiKeyHeader { get; set; }

    [JsonConverter(typeof(RawMeasurementCountConverter))]
    public string? Measurements { get; set; }

    public string? OutputFile { get; set; }
    public int? ChunkBytes { get; set; }
    public int? Seed { get; set; }
    public int? TimeoutSeconds { get; set; }
    public bool? Metrics { get; set; }
    public bool? DisableMeasurementsCountCheck { get; set; }
}
