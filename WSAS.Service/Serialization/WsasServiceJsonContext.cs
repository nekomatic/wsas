using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;

namespace WSAS.Service.Serialization;

internal sealed record HealthStatusResponse(string Status);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ProblemDetails))]
[JsonSerializable(typeof(HealthStatusResponse))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(int))]
internal sealed partial class WsasServiceJsonContext : JsonSerializerContext;
