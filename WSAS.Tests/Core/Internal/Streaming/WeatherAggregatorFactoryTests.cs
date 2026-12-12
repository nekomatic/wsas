using System.Collections.Concurrent;
using WSAS.Common.Abstractions;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Parsing;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Internal.Streaming;
using WSAS.Core.Options;
using WSAS.Tests.Core.TestDoubles;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace WSAS.Tests.Core.Internal.Streaming;

[TestClass]
public sealed class WeatherAggregatorFactoryTests
{
    private static WeatherAggregatorFactory CreateFactory()
    {
        var options = MSOptions.Create(new WsasCoreOptions());
        return new WeatherAggregatorFactory(
            new JsonlRecordParser(),
            new StationAccumulatorFactory(new StationNameNormalizer(), options),
            new JsonlResultWriter(options),
            options,
            new RecordingLoggerFactory());
    }

    [TestMethod(DisplayName = "Generates monotonic fallback correlation IDs and isolated sessions when correlation ID is omitted or blank.")]
    public void Create_WithoutExplicitIdOrWithBlankId_GeneratesMonotonicIds()
    {
        WeatherAggregatorFactory factory = CreateFactory();

        using IWeatherAggregator s1 = factory.Create();
        using IWeatherAggregator s2 = factory.Create("");
        using IWeatherAggregator s3 = factory.Create("   ");
        using IWeatherAggregator s4 = factory.Create("req-explicit");

        Assert.AreEqual("wsas-1", s1.CorrelationId);
        Assert.AreEqual("wsas-2", s2.CorrelationId);
        Assert.AreEqual("wsas-3", s3.CorrelationId);
        Assert.AreEqual("req-explicit", s4.CorrelationId);
        Assert.AreNotSame(s1, s2);
    }

    [TestMethod(DisplayName = "Generates unique non-colliding correlation IDs and independent sessions under concurrent Create calls.")]
    public async Task Create_ConcurrentCalls_ProduceUniqueCorrelationIds()
    {
        WeatherAggregatorFactory factory = CreateFactory();
        var ids = new ConcurrentBag<string>();

        Task[] tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() =>
            {
                for (int i = 0; i < 50; i++)
                {
                    using IWeatherAggregator session = factory.Create();
                    ids.Add(session.CorrelationId);
                }
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.AreEqual(400, ids.Count);
        Assert.AreEqual(400, ids.Distinct(StringComparer.Ordinal).Count());
    }
}
