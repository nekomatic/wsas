using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core;
using WSAS.Service.Auth;
using WSAS.Service.Configuration;
using WSAS.Service.Endpoints;
using WSAS.Service.Logging;
using WSAS.Service.Middleware;
using WSAS.Service.Options;
using WSAS.Service.Serialization;

namespace WSAS.Service;

/// <summary>
/// ASP.NET Core composition root for the Weather Station Aggregation Service (WSAS).
/// Declared <c>public abstract</c> solely to support <c>WebApplicationFactory&lt;Program&gt;</c> in integration tests.
/// </summary>
public abstract class Program
{
    public static void Main(string[] args)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(args);

        // Load directory-mounted container secrets (e.g., /run/secrets/Authentication__ApiKey) when present.
        builder.Configuration.AddKeyPerFile(
            directoryPath: WsasServiceConstants.ContainerSecretsDirectory,
            optional: true,
            reloadOnChange: false);

        ConfigureLogging(builder);
        ConfigureOptions(builder);
        ConfigureCoreServices(builder);

        WebApplication app = builder.Build();
        ConfigureHttpPipeline(app);
        RegisterLifecycleLogging(app);

        app.Run();
    }

    private static void ConfigureLogging(WebApplicationBuilder builder)
    {
        // CreateSlimBuilder registers only SimpleConsole by default; register both built-in
        // formatters (json/simple) and bind Logging:Console dynamically so containers can switch
        // formats at runtime via configuration/env vars without rebuilding or reflection.
        builder.Logging.AddJsonConsole();
        builder.Logging.AddSimpleConsole();

        builder.Services.AddOptions<ConsoleLoggerOptions>()
            .Configure<IConfiguration>(static (options, configuration) =>
            {
                IConfigurationSection consoleSection = configuration.GetSection(WsasServiceConstants.ConsoleLoggingSection);
                string? formatterName = consoleSection[WsasServiceConstants.ConsoleFormatterNameKey];
                if (!string.IsNullOrWhiteSpace(formatterName))
                {
                    options.FormatterName = formatterName;
                }

                if (Enum.TryParse(consoleSection[WsasServiceConstants.ConsoleStderrThresholdKey], ignoreCase: true, out LogLevel threshold))
                {
                    options.LogToStandardErrorThreshold = threshold;
                }
            });

        builder.Services.Configure<SimpleConsoleFormatterOptions>(static options =>
        {
            options.SingleLine = true;
            options.UseUtcTimestamp = true;
            options.TimestampFormat = WsasServiceConstants.SimpleTimestampFormat;
        });

        builder.Services.Configure<JsonConsoleFormatterOptions>(static options =>
        {
            options.UseUtcTimestamp = true;
            options.TimestampFormat = WsasServiceConstants.JsonTimestampFormat;
        });
    }

    private static void ConfigureOptions(WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<WsasStreamingOptions>()
            .BindConfiguration(WsasStreamingOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<WsasStreamingOptions>, WsasStreamingOptionsValidator>();

        builder.Services.AddOptions<KestrelServerOptions>()
            .Configure<IOptions<WsasStreamingOptions>>(static (serverOptions, streamingOptions) =>
                streamingOptions.Value.ApplyTo(serverOptions.Limits));

        // Align Host graceful shutdown drain window with Wsas:Streaming:ShutdownTimeoutSeconds for in-flight 10+ GB streams.
        builder.Services.AddOptions<HostOptions>()
            .Configure<IOptions<WsasStreamingOptions>>(static (hostOptions, streamingOptions) =>
                hostOptions.ShutdownTimeout = TimeSpan.FromSeconds(streamingOptions.Value.ShutdownTimeoutSeconds));

        builder.Services.ConfigureHttpJsonOptions(static options =>
            options.SerializerOptions.TypeInfoResolverChain.Insert(0, WsasServiceJsonContext.Default));

        builder.Services.AddOptions<WsasAuthenticationOptions>()
            .BindConfiguration(WsasAuthenticationOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IPostConfigureOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsPostConfigure>();
        builder.Services.AddSingleton<IValidateOptions<WsasAuthenticationOptions>, WsasAuthenticationOptionsValidator>();

        builder.Services.AddOptions<WsasCoreOptions>()
            .BindConfiguration(WsasCoreOptions.SectionName)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<WsasCoreOptions>, WsasCoreOptionsValidator>();

        // Enable standardized RFC 9457 JSON error responses (ProblemDetails) and OpenAPI schema generation.
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();
    }

    private static void ConfigureCoreServices(WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<ApiKeyValidator>();

        builder.Services.AddSingleton<IWeatherAggregatorFactory>(static sp =>
        {
            Result<AggregationError, IWeatherAggregatorFactory> factoryResult = WsasCoreFactory.CreateAggregatorFactory(
                sp.GetRequiredService<IOptions<WsasCoreOptions>>().Value,
                sp.GetRequiredService<ILoggerFactory>());

            if (factoryResult.TryGetValue(out IWeatherAggregatorFactory? factory))
            {
                return factory;
            }

            string message = factoryResult.TryGetError(out AggregationError error)
                ? error.Message
                : "Failed to initialize WSAS.Core aggregator factory.";
            throw new InvalidOperationException(message);
        });

        builder.Services.AddSingleton<JsonlResultWriter>(static sp =>
            new JsonlResultWriter(sp.GetRequiredService<IOptions<WsasCoreOptions>>().Value.FlushBatchSize));
    }

    private static void ConfigureHttpPipeline(WebApplication app)
    {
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
                coreOptions.MaxRecords,
                coreOptions.RoundingMode,
                coreOptions.FlushBatchSize,
                streamingOptions.MinRequestBodyGracePeriodSeconds,
                streamingOptions.RequestHeadersTimeoutSeconds,
                streamingOptions.KeepAliveTimeoutSeconds,
                streamingOptions.ShutdownTimeoutSeconds);
        });

        app.Lifetime.ApplicationStopping.Register(() => WsasServiceLogMessages.ServiceStopping(app.Logger));
        app.Lifetime.ApplicationStopped.Register(() => WsasServiceLogMessages.ServiceStopped(app.Logger));
    }
}
