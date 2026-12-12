using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace WSAS.Service.IntegrationTests.Infrastructure;

internal sealed class WsasWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string DefaultTestApiKey = "wsas_integration_test_key_0123456789abcdef";

    private readonly Dictionary<string, string?> _overrides;
    private readonly string _environmentName;

    public WsasWebApplicationFactory(
        IReadOnlyDictionary<string, string?>? configOverrides = null,
        string environmentName = "Production")
    {
        _environmentName = environmentName;
        _overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authentication:ApiKey"] = DefaultTestApiKey,
        };

        if (configOverrides is not null)
        {
            foreach (KeyValuePair<string, string?> pair in configOverrides)
            {
                _overrides[pair.Key] = pair.Value;
            }
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environmentName);
        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(_overrides);
        });
    }
}
