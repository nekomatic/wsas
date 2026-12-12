using System.Text.Json;
using Microsoft.Extensions.Options;
using WSAS.Core.DependencyInjection;
using WSAS.Service.Auth;
using WSAS.Service.Endpoints;
using WSAS.Service.Middleware;
using WSAS.Service.Options;
using WSAS.Service.Serialization;

namespace WSAS.Service;

public partial class Program
{
    public static void Main(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);

        builder.WebHost.ConfigureKestrel(serverOptions =>
        {
            serverOptions.Limits.MaxRequestBodySize = null;
            serverOptions.Limits.MinRequestBodyDataRate = null;
        });

        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, WsasServiceJsonContext.Default);
        });

        builder.Services.AddOptions<WsasAuthenticationOptions>()
            .Configure<IConfiguration>(static (options, configuration) =>
            {
                IConfigurationSection section = configuration.GetSection(WsasAuthenticationOptions.SectionName);
                options.ApiKey = section[nameof(WsasAuthenticationOptions.ApiKey)] ?? string.Empty;

                string? headerName = section[nameof(WsasAuthenticationOptions.HeaderName)];
                if (!string.IsNullOrWhiteSpace(headerName))
                {
                    options.HeaderName = headerName;
                }

                if (int.TryParse(section[nameof(WsasAuthenticationOptions.MaxHeaderBytes)], out int maxHeaderBytes))
                {
                    options.MaxHeaderBytes = maxHeaderBytes;
                }
            })
            .ValidateOnStart();

        builder.Services.AddSingleton<IPostConfigureOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsPostConfigure>();
        builder.Services.AddSingleton<IValidateOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsValidator>();
        builder.Services.AddSingleton<ApiKeyValidator>();

        builder.Services.AddWsasCore(coreOptions =>
        {
            IConfigurationSection coreSection = builder.Configuration.GetSection("Wsas:Core");
            if (int.TryParse(coreSection["InitialCapacity"], out int initialCapacity))
            {
                coreOptions.InitialCapacity = initialCapacity;
            }

            if (int.TryParse(coreSection["MaxUniqueStations"], out int maxUniqueStations))
            {
                coreOptions.MaxUniqueStations = maxUniqueStations;
            }

            if (int.TryParse(coreSection["MaxLineBytes"], out int maxLineBytes))
            {
                coreOptions.MaxLineBytes = maxLineBytes;
            }

            if (Enum.TryParse(coreSection["RoundingMode"], ignoreCase: true, out MidpointRounding roundingMode))
            {
                coreOptions.RoundingMode = roundingMode;
            }

            if (int.TryParse(coreSection["FlushBatchSize"], out int flushBatchSize))
            {
                coreOptions.FlushBatchSize = flushBatchSize;
            }
        });

        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();

        WebApplication app = builder.Build();

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();

        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        app.MapWeatherAggregationEndpoints();

        app.Run();
    }
}
