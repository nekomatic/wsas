using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace WSAS.Service.Serialization;

/// <summary>
/// Native AOT source-generated JSON serializer context for all service DTOs and RFC 9457 ProblemDetails.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(HealthStatusResponse))]
[JsonSerializable(typeof(AggregateMetricsLine))]
// Register primitive value types explicitly so ProblemDetails.Extensions (IDictionary<string, object?>)
// serializes errorCode/correlationId (string) and lineNumber (long) without reflection under Native AOT.
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(int))]
internal sealed partial class WsasServiceJsonContext : JsonSerializerContext;
