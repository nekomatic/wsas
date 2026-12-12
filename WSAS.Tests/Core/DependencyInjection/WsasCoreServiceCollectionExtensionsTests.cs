using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Core.DependencyInjection;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Parsing;
using WSAS.Core.Internal.Streaming;
using WSAS.Core.Options;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.DependencyInjection;

[TestClass]
public sealed class WsasCoreServiceCollectionExtensionsTests
{
    [TestMethod(DisplayName = "AddWsasCore registers and validates all internal services under strict scope and build validation.")]
    public void AddWsasCore_ResolvesFactoryAndPassesValidation()
    {
        var services = new ServiceCollection();
        services.AddWsasCore(options =>
        {
            options.InitialCapacity = 16;
            options.MaxUniqueStations = 128;
        });

        using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        Assert.IsInstanceOfType<WeatherAggregatorFactory>(factory);

        using IWeatherAggregator session = factory.Create("req-di-01");
        Assert.AreEqual("req-di-01", session.CorrelationId);
    }

    [TestMethod(DisplayName = "AddWsasCore resolves cleanly without AddLogging registered by falling back to NullLoggerFactory.")]
    public void AddWsasCore_ResolvesWithoutLoggingRegistered()
    {
        var services = new ServiceCollection();
        services.AddWsasCore();

        using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        using IWeatherAggregator session = factory.Create("no-logging");
        Assert.AreEqual("no-logging", session.CorrelationId);
    }

    [TestMethod(DisplayName = "AddWsasCore shares host ILoggerFactory whether logging is registered before or after AddWsasCore.")]
    public void AddWsasCore_SharesHostLoggerFactoryRegardlessOfOrder()
    {
        foreach (bool registerLoggingFirst in new[] { true, false })
        {
            var loggerFactory = new RecordingLoggerFactory();
            var services = new ServiceCollection();

            if (registerLoggingFirst)
            {
                services.AddSingleton<ILoggerFactory>(loggerFactory);
                services.AddWsasCore();
            }
            else
            {
                services.AddWsasCore();
                services.AddSingleton<ILoggerFactory>(loggerFactory);
            }

            using ServiceProvider provider = services.BuildServiceProvider();
            IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
            using IWeatherAggregator session = factory.Create($"order-{registerLoggingFirst}");

            Assert.IsTrue(loggerFactory.Entries.Any(e => e.EventId.Id == 1000 && e.Message.Contains($"order-{registerLoggingFirst}")));
        }
    }

    [TestMethod(DisplayName = "Calling AddWsasCore twice preserves pre-registered internal overrides and avoids duplicate registrations.")]
    public void AddWsasCore_IsIdempotentAndPreservesTryAddOverrides()
    {
        var services = new ServiceCollection();
        var customNormalizer = new CustomHashNormalizer((_, _) => 0x1234UL);
        services.AddSingleton<IStationNameNormalizer>(customNormalizer);

        services.AddWsasCore(o => o.InitialCapacity = 8);
        services.AddWsasCore(o => o.MaxUniqueStations = 64);

        using ServiceProvider provider = services.BuildServiceProvider();
        IStationNameNormalizer resolvedNormalizer = provider.GetRequiredService<IStationNameNormalizer>();
        WsasCoreOptions resolvedOptions = provider.GetRequiredService<IOptions<WsasCoreOptions>>().Value;

        Assert.AreSame(customNormalizer, resolvedNormalizer);
        Assert.AreEqual(8, resolvedOptions.InitialCapacity);
        Assert.AreEqual(64, resolvedOptions.MaxUniqueStations);
        Assert.HasCount(1, provider.GetServices<IWeatherAggregatorFactory>().ToArray());
        Assert.HasCount(1, provider.GetServices<IJsonlRecordParser>().ToArray());
    }

    [TestMethod(DisplayName = "AddWsasCore throws ArgumentNullException when services or configure delegate is null.")]
    public void AddWsasCore_ThrowsOnNullArguments()
    {
        IServiceCollection? nullServices = null;
        Assert.ThrowsExactly<ArgumentNullException>(() => nullServices!.AddWsasCore());
        Assert.ThrowsExactly<ArgumentNullException>(() => nullServices!.AddWsasCore(_ => { }));

        var services = new ServiceCollection();
        Assert.ThrowsExactly<ArgumentNullException>(() => services.AddWsasCore(null!));
    }

    [TestMethod(DisplayName = "WSAS.Core assembly exports only WsasCoreOptions and WsasCoreServiceCollectionExtensions publicly.")]
    public void AssemblyExportedTypes_ExposesOnlyApprovedPublicSurface()
    {
        string[] exportedTypeNames = typeof(WsasCoreOptions).Assembly
            .GetExportedTypes()
            .Select(t => t.FullName!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        string[] expected =
        [
            typeof(WsasCoreServiceCollectionExtensions).FullName!,
            typeof(WsasCoreOptions).FullName!
        ];
        Array.Sort(expected, StringComparer.Ordinal);

        CollectionAssert.AreEqual(expected, exportedTypeNames);
    }
}
