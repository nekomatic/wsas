using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using WSAS.Core.DependencyInjection;
using WSAS.Core.Options;
using WSAS.Service.Auth;
using WSAS.Service.Endpoints;
using WSAS.Service.Logging;
using WSAS.Service.Middleware;
using WSAS.Service.Options;
using WSAS.Service.Serialization;

// ReSharper disable once IdentifierTypo
namespace WSAS.Service;

public abstract class Program
{
    public static void Main(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);

        builder.Services.AddOptions<WsasStreamingOptions>()
            .BindConfiguration(WsasStreamingOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<WsasStreamingOptions>, WsasStreamingOptionsValidator>();

        builder.Services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<WsasStreamingOptions>>(static (serverOptions, streamingOptions) => { streamingOptions.Value.ApplyTo(serverOptions.Limits); });

        // Align Host graceful shutdown drain window with Wsas:Streaming:ShutdownTimeoutSeconds for in-flight 10+ GB streams.
        builder.Services.AddOptions<HostOptions>()
            .Configure<IOptions<WsasStreamingOptions>>(static (hostOptions, streamingOptions) =>
            {
                hostOptions.ShutdownTimeout = TimeSpan.FromSeconds(streamingOptions.Value.ShutdownTimeoutSeconds);
            });

        builder.Services.ConfigureHttpJsonOptions(options => { options.SerializerOptions.TypeInfoResolverChain.Insert(0, WsasServiceJsonContext.Default); });

        builder.Services.AddOptions<WsasAuthenticationOptions>()
            .BindConfiguration(WsasAuthenticationOptions.SectionName)
            .ValidateOnStart();

        builder.Services.AddSingleton<IPostConfigureOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsPostConfigure>();
        builder.Services.AddSingleton<IValidateOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsValidator>();
        builder.Services.AddSingleton<ApiKeyValidator>();

        builder.Services.AddWsasCore();
        builder.Services.AddOptions<WsasCoreOptions>()
            .BindConfiguration(WsasCoreOptions.SectionName)
            .ValidateOnStart();

        // Enable standardized RFC 9457 JSON error responses (ProblemDetails) and OpenAPI schema generation.
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();

        WebApplication app = builder.Build();
        WsasServiceLogMessages.HostPipelineBuilding(app.Logger);

        // Run API-key authentication first on every request so unauthorized callers are rejected (401) before reading any stream data.
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        WsasServiceLogMessages.AuthenticationMiddlewareRegistered(app.Logger);

        // Expose the OpenAPI specification endpoint when running in the Development environment.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            WsasServiceLogMessages.DevelopmentOpenApiMapped(app.Logger);
        }

        app.MapWeatherAggregationEndpoints();
        WsasServiceLogMessages.WeatherEndpointsMapped(app.Logger);

        RegisterLifecycleLogging(app);

        app.Run();
    }

    private static void RegisterLifecycleLogging(WebApplication app)
    {
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            WsasAuthenticationOptions authOptions = app.Services.GetRequiredService<IOptions<WsasAuthenticationOptions>>().Value;
            WsasStreamingOptions streamingOptions = app.Services.GetRequiredService<IOptions<WsasStreamingOptions>>().Value;
            WsasCoreOptions coreOptions = app.Services.GetRequiredService<IOptions<WsasCoreOptions>>().Value;

            WsasServiceLogMessages.ServiceStarted(
                app.Logger,
                app.Environment.EnvironmentName,
                authOptions.HeaderName,
                authOptions.MaxHeaderBytes,
                streamingOptions.MaxRequestBodyBytes,
                streamingOptions.MinRequestBodyBytesPerSecond,
                coreOptions.MaxUniqueStations);

            WsasServiceLogMessages.ServiceConfigurationDetails(
                app.Logger,
                coreOptions.InitialCapacity,
                coreOptions.MaxLineBytes,
                coreOptions.RoundingMode,
                coreOptions.FlushBatchSize,
                streamingOptions.MinRequestBodyGracePeriodSeconds,
                streamingOptions.RequestHeadersTimeoutSeconds,
                streamingOptions.KeepAliveTimeoutSeconds,
                streamingOptions.ShutdownTimeoutSeconds);
        });

        app.Lifetime.ApplicationStopping.Register(() => { WsasServiceLogMessages.ServiceStopping(app.Logger); });

        app.Lifetime.ApplicationStopped.Register(() => { WsasServiceLogMessages.ServiceStopped(app.Logger); });
    }
}
