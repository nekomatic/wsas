using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Core.DependencyInjection;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationConcurrencyTests
{
    [TestMethod(DisplayName = "Shared singleton DI services process 16 concurrent multi-chunk sessions with zero cross-contamination.")]
    public async Task ParallelSessions_SharedFactory_ProduceIsolatedExactResults()
    {
        var services = new ServiceCollection();
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 8;
            o.MaxUniqueStations = 1_000;
            o.FlushBatchSize = 4;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async workerId =>
            {
                StationFixtureGroup group = StationFixtures.AllGroups[workerId];
                string uniqueStation = $"Worker-{workerId:D2}";
                decimal offsetTemp = workerId - 5.0m;

                var sb = new StringBuilder();
                for (int v = 0; v < group.Variants.Length; v++)
                {
                    sb.Append($"{{\"stationName\":\"{group.Variants[v]}\",\"temperature\":{workerId}.0}}\n");
                }
                sb.Append($"{{\"stationName\":\"{uniqueStation}\",\"temperature\":{offsetTemp:0.0}}}\n");

                await using IWeatherAggregator session = factory.Create($"parallel-{workerId}");
                ReadOnlySequence<byte> chunk = StationFixtures.CreateChunkedSequence(sb.ToString(), (workerId % 5) + 3);
                Assert.IsTrue((await session.PushAsync(chunk, isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
                Assert.AreEqual(7L, summary.LinesProcessed);
                Assert.AreEqual(2, summary.UniqueStations);

                var pipe = new Pipe();
                Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
                await pipe.Writer.CompleteAsync();

                Assert.IsTrue(session.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
                var actual = new List<StationAggregateResult>();
                await foreach (StationAggregateResult item in stream)
                {
                    actual.Add(item);
                }

                Dictionary<string, StationAggregateResult> map = actual.ToDictionary(r => r.StationName, StringComparer.Ordinal);
                Assert.AreEqual((decimal)workerId, map[group.ExpectedCamelCase].Mean);
                Assert.AreEqual(offsetTemp, map[uniqueStation].Mean);
            })
            .ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Mid-stream faults and cancellations in sibling sessions never stall or corrupt healthy concurrent sessions.")]
    public async Task ParallelSessions_HalfFaultAndCancel_HealthySiblingsSucceed()
    {
        var services = new ServiceCollection();
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 2;
            o.MaxUniqueStations = 3;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async i =>
            {
                await using IWeatherAggregator session = factory.Create($"mixed-{i}");
                if (i % 4 == 0)
                {
                    ReadOnlySequence<byte> badJson = StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\",\"temperature\":1.0}\n{bad}\n", 5);
                    Assert.IsTrue((await session.PushAsync(badJson, isCompleted: true)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.MalformedJson, err.Code);
                }
                else if (i % 4 == 1)
                {
                    ReadOnlySequence<byte> capExceeded = StationFixtures.CreateChunkedSequence(
                        "{\"stationName\":\"A\",\"temperature\":1.0}\n" +
                        "{\"stationName\":\"B\",\"temperature\":2.0}\n" +
                        "{\"stationName\":\"C\",\"temperature\":3.0}\n" +
                        "{\"stationName\":\"D\",\"temperature\":4.0}\n", 7);
                    Assert.IsTrue((await session.PushAsync(capExceeded, isCompleted: true)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, err.Code);
                }
                else if (i % 4 == 2)
                {
                    using var cts = new CancellationTokenSource();
                    cts.Cancel();
                    Assert.IsTrue((await session.PushAsync(ReadOnlySequence<byte>.Empty, false, cts.Token)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
                }
                else
                {
                    ReadOnlySequence<byte> ok = StationFixtures.CreateChunkedSequence(
                        $"{{\"stationName\":\"Healthy-{i}\",\"temperature\":12.5}}\n", 4);
                    Assert.IsTrue((await session.PushAsync(ok, isCompleted: true)).TryGetValue(out _));
                    Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
                    Assert.AreEqual(new AggregationSummary(1, 1), summary);
                }
            })
            .ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Reused ArrayPool buffers from high-cardinality disposed sessions never leak stale keys or stats into subsequent small sessions.")]
    public async Task ArrayPoolHygiene_HighToLowReuseCycles_ZeroStaleLeakage()
    {
        var services = new ServiceCollection();
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 4;
            o.MaxUniqueStations = 1_000;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        var bigSb = new StringBuilder();
        for (int s = 0; s < 550; s++)
        {
            bigSb.Append($"{{\"stationName\":\"HeavyStation-{s:D4}\",\"temperature\":55.5}}\n");
        }
        byte[] bigBytes = Encoding.UTF8.GetBytes(bigSb.ToString());

        for (int cycle = 0; cycle < 50; cycle++)
        {
            await using (IWeatherAggregator bigSession = factory.Create($"big-{cycle}"))
            {
                Assert.IsTrue((await bigSession.PushAsync(new ReadOnlySequence<byte>(bigBytes), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await bigSession.CompleteAsync()).TryGetValue(out AggregationSummary bigSummary));
                Assert.AreEqual(550, bigSummary.UniqueStations);
            }

            await using (IWeatherAggregator smallSession = factory.Create($"small-{cycle}"))
            {
                string smallPayload =
                    "{\"stationName\":\"Tiny Alpha\",\"temperature\":1.0}\n" +
                    "{\"stationName\":\"Tiny Beta\",\"temperature\":2.0}\n" +
                    "{\"stationName\":\"Tiny Gamma\",\"temperature\":3.0}\n";
                Assert.IsTrue((await smallSession.PushAsync(StationFixtures.CreateChunkedSequence(smallPayload, 64), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await smallSession.CompleteAsync()).TryGetValue(out AggregationSummary smallSummary));
                Assert.AreEqual(new AggregationSummary(3, 3), smallSummary);

                Assert.IsTrue(smallSession.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
                var items = new List<StationAggregateResult>();
                await foreach (StationAggregateResult item in stream)
                {
                    items.Add(item);
                }

                CollectionAssert.AreEqual(
                    new[]
                    {
                        new StationAggregateResult("Tiny Alpha", 1.0m, 1.0m, 1.0m),
                        new StationAggregateResult("Tiny Beta", 2.0m, 2.0m, 2.0m),
                        new StationAggregateResult("Tiny Gamma", 3.0m, 3.0m, 3.0m)
                    },
                    items);
            }
        }
    }

    [TestMethod(DisplayName = "Concurrent Create() and explicit-ID sessions isolate every structured log event to its owning correlation ID.")]
    public async Task ConcurrentCorrelationIdAndLoggingIsolation_TagsEveryEventCorrectly()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore();

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        string[] observedAutoIds = new string[16];
        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async i =>
            {
                bool useAuto = i % 2 == 0;
                string? explicitId = useAuto ? null : $"explicit-worker-{i:D2}";
                await using IWeatherAggregator session = explicitId is null ? factory.Create() : factory.Create(explicitId);
                string cid = session.CorrelationId;
                observedAutoIds[i] = cid;

                Assert.IsTrue((await session.PushAsync(StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\",\"temperature\":1.0}\n", 64), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
                Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
                await session.DisposeAsync();
            })
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.AreEqual(16, observedAutoIds.Distinct(StringComparer.Ordinal).Count());
        foreach (string cid in observedAutoIds)
        {
            int[] events = loggerFactory.Entries
                .Where(e => e.Message.Contains(cid))
                .Select(e => e.EventId.Id)
                .OrderBy(id => id)
                .ToArray();
            CollectionAssert.AreEqual(new[] { 1000, 1001, 1003, 1004 }, events);
        }
    }

    [TestMethod(DisplayName = "Independent DI containers isolate contrasting WsasCoreOptions concurrently without shared mutable static state.")]
    public async Task IndependentContainers_ContrastingOptions_RemainCompletelyIsolated()
    {
        var servicesAway = new ServiceCollection();
        servicesAway.AddWsasCore(o =>
        {
            o.InitialCapacity = 2;
            o.RoundingMode = MidpointRounding.AwayFromZero;
            o.MaxUniqueStations = 2;
            o.MaxLineBytes = 256;
        });

        var servicesEven = new ServiceCollection();
        servicesEven.AddWsasCore(o =>
        {
            o.InitialCapacity = 2;
            o.RoundingMode = MidpointRounding.ToEven;
            o.MaxUniqueStations = 10;
            o.MaxLineBytes = 128;
        });

        await using ServiceProvider pAway = servicesAway.BuildServiceProvider();
        await using ServiceProvider pEven = servicesEven.BuildServiceProvider();

        IWeatherAggregatorFactory fAway = pAway.GetRequiredService<IWeatherAggregatorFactory>();
        IWeatherAggregatorFactory fEven = pEven.GetRequiredService<IWeatherAggregatorFactory>();

        string midpointPayload =
            "{\"stationName\":\"A\",\"temperature\":0.0}\n" +
            "{\"stationName\":\"A\",\"temperature\":0.1}\n";

        Task<decimal> tAway = Task.Run(async () =>
        {
            await using IWeatherAggregator s = fAway.Create("away");
            Assert.IsTrue((await s.PushAsync(StationFixtures.CreateChunkedSequence(midpointPayload, 20), isCompleted: true)).TryGetValue(out _));
            Assert.IsTrue((await s.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue(s.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
            await foreach (StationAggregateResult item in stream)
            {
                return item.Mean;
            }
            return -1m;
        });

        Task<decimal> tEven = Task.Run(async () =>
        {
            await using IWeatherAggregator s = fEven.Create("even");
            Assert.IsTrue((await s.PushAsync(StationFixtures.CreateChunkedSequence(midpointPayload, 20), isCompleted: true)).TryGetValue(out _));
            Assert.IsTrue((await s.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue(s.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
            await foreach (StationAggregateResult item in stream)
            {
                return item.Mean;
            }
            return -1m;
        });

        Assert.AreEqual(0.1m, await tAway);
        Assert.AreEqual(0.0m, await tEven);
    }
}
