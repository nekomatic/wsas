using System.Text.Json;
using System.Text.Json.Serialization;
using WSAS.Client.Http;

namespace WSAS.Client.Configuration;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(ClientConfigFileDto))]
[JsonSerializable(typeof(ProblemDetailsDto))]
internal sealed partial class ClientConfigJsonContext : JsonSerializerContext;
