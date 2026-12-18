using System.Text.Json;
using WSAS.Common.Abstractions;
using WSAS.Service.Configuration;
using WSAS.Service.Serialization;

namespace WSAS.Service.Endpoints;

/// <summary>
/// Maps health and streaming weather-station aggregation endpoints using AOT-safe <see cref="RequestDelegate"/> handlers.
/// </summary>
internal static class WeatherAggregationEndpoints
{
    /// <summary>
    /// Resolves singleton endpoint dependencies once at startup and binds all service routes.
    /// </summary>
    public static WebApplication MapWeatherAggregationEndpoints(this WebApplication app)
    {
        var services = new WeatherAggregationServices(
            app.Services.GetRequiredService<IWeatherAggregatorFactory>(),
            app.Services.GetRequiredService<JsonlResultWriter>(),
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(WeatherAggregationEndpoints).FullName!));

        app.MapGet(WsasServiceConstants.HealthRoute, HandleHealthAsync)
            .WithName("HealthCheck");

        app.MapPost(
                WsasServiceConstants.AggregateRoute,
                httpContext => WeatherAggregationHandler.HandleAsync(httpContext, services, includeResponseMetrics: false))
            .WithName("AggregateWeatherStations");

        app.MapPost(
                WsasServiceConstants.AggregateMetricsRoute,
                httpContext => WeatherAggregationHandler.HandleAsync(httpContext, services, includeResponseMetrics: true))
            .WithName("AggregateWeatherStationsWithMetrics");

        return app;
    }

    private static Task HandleHealthAsync(HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCodes.Status200OK;
        httpContext.Response.ContentType = WsasServiceConstants.JsonContentType;

        return JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            new HealthStatusResponse(WsasServiceConstants.HealthyStatusValue),
            WsasServiceJsonContext.Default.HealthStatusResponse,
            httpContext.RequestAborted);
    }
}
