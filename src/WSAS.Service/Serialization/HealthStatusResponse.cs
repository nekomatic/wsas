namespace WSAS.Service.Serialization;

/// <summary>
/// JSON payload returned by the <c>/health</c> endpoint.
/// </summary>
internal sealed record HealthStatusResponse(string Status);
