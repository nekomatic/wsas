using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Core;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationConcurrencyTests
{
    [TestMethod(DisplayName = "Processes 16 concurrent multi-chunk sessions on a shared isolated factory with zero cross-contamination.")]
    public async Task ParallelSessions_SharedFactory_ProduceIsolatedExactResults()
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(new MutableTestCoreConfiguration
        {
            InitialCapacity = 8,
            MaxUniqueStations = 1_000
        });

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async workerId =>
            {
                StationFixtureGroup group = StationFixtures.AllGroups[workerId];
                string uniqueStation = $"Worker-{workerId:D2}";
                decimal offsetTemp = workerId - 5.0m;

                var sb = new StringBuilder();
                for (int v = 0; v < group.Variants.Length; v++)
                {
                    JsonlPayloadBuilder.AppendMeasurement(sb, group.Variants[v], workerId);
                }

                JsonlPayloadBuilder.AppendMeasurement(sb, uniqueStation, (double)offsetTemp);

                await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, $"parallel-{workerId}");
                PipeReader reader = PipeTestHelper.CreateChunkedReader(sb.ToString(), (workerId % 5) + 3);

                Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
                await reader.CompleteAsync();

                Assert.AreEqual(7L, result.LinesProcessed);
                Assert.AreEqual(2, result.UniqueStations);

                Dictionary<string, StationAggregateResult> map = result.Stations.ToDictionary(r => r.StationName, StringComparer.Ordinal);
                Assert.AreEqual(workerId, map[group.ExpectedCamelCase].Mean);
                Assert.AreEqual(offsetTemp, map[uniqueStation].Mean);
            })
            .ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Isolates mid-stream faults and cancellations so sibling concurrent sessions succeed without stalling or corruption.")]
    public async Task ParallelSessions_HalfFaultAndCancel_HealthySiblingsSucceed()
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(new MutableTestCoreConfiguration
        {
            InitialCapacity = 2,
            MaxUniqueStations = 3
        });

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async i =>
            {
                await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, $"mixed-{i}");
                if (i % 4 == 0)
                {
                    PipeReader badJson = PipeTestHelper.CreateChunkedReader(
                        JsonlPayloadBuilder.MeasurementLine("A", 1.0) + "{bad}\n", 5);
                    Assert.IsTrue((await session.ProcessAsync(badJson)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.MalformedJson, err.Code);
                    await badJson.CompleteAsync();
                }
                else if (i % 4 == 1)
                {
                    PipeReader capExceeded = PipeTestHelper.CreateChunkedReader(
                        JsonlPayloadBuilder.Measurements([("A", 1.0), ("B", 2.0), ("C", 3.0), ("D", 4.0)]), 7);
                    Assert.IsTrue((await session.ProcessAsync(capExceeded)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, err.Code);
                    await capExceeded.CompleteAsync();
                }
                else if (i % 4 == 2)
                {
                    using var cts = new CancellationTokenSource();
                    await cts.CancelAsync();
                    PipeReader emptyReader = PipeTestHelper.CreateChunkedReader("", 16);
                    Assert.IsTrue((await session.ProcessAsync(emptyReader, cts.Token)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
                    await emptyReader.CompleteAsync();
                }
                else
                {
                    PipeReader ok = PipeTestHelper.CreateChunkedReader(
                        JsonlPayloadBuilder.MeasurementLine($"Healthy-{i}", 12.5), 4);
                    Assert.IsTrue((await session.ProcessAsync(ok)).TryGetValue(out AggregationResult result));
                    await ok.CompleteAsync();
                    Assert.AreEqual(1L, result.LinesProcessed);
                    Assert.AreEqual(1, result.UniqueStations);
                }
            })
            .ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Prevents stale key or stat leakage across repeated high-to-low cardinality sessions on a shared factory.")]
    public async Task RepeatedHighToLowCardinalityCycles_ZeroStaleLeakage()
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(new MutableTestCoreConfiguration
        {
            InitialCapacity = 4,
            MaxUniqueStations = 1_000
        });

        var bigSb = new StringBuilder();
        for (int s = 0; s < 550; s++)
        {
            JsonlPayloadBuilder.AppendMeasurement(bigSb, $"HeavyStation-{s:D4}", 55.5);
        }

        byte[] bigBytes = Encoding.UTF8.GetBytes(bigSb.ToString());

        for (int cycle = 0; cycle < 50; cycle++)
        {
            await using (IWeatherAggregator bigSession = PipeTestHelper.RequireSession(factory, $"big-{cycle}"))
            {
                PipeReader bigReader = PipeTestHelper.CreateChunkedReader(bigBytes, 1024);
                Assert.IsTrue((await bigSession.ProcessAsync(bigReader)).TryGetValue(out AggregationResult bigResult));
                await bigReader.CompleteAsync();
                Assert.AreEqual(550, bigResult.UniqueStations);
            }

            await using (IWeatherAggregator smallSession = PipeTestHelper.RequireSession(factory, $"small-{cycle}"))
            {
                string smallPayload = JsonlPayloadBuilder.Measurements(
                [
                    ("Tiny Alpha", 1.0),
                    ("Tiny Beta", 2.0),
                    ("Tiny Gamma", 3.0),
                ]);
                PipeReader smallReader = PipeTestHelper.CreateChunkedReader(smallPayload, 64);
                Assert.IsTrue((await smallSession.ProcessAsync(smallReader)).TryGetValue(out AggregationResult smallResult));
                await smallReader.CompleteAsync();

                Assert.AreEqual(3L, smallResult.LinesProcessed);
                Assert.AreEqual(3, smallResult.UniqueStations);
                CollectionAssert.AreEqual(
                    new[]
                    {
                        new StationAggregateResult("Tiny Alpha", 1.0m, 1.0m, 1.0m),
                        new StationAggregateResult("Tiny Beta", 2.0m, 2.0m, 2.0m),
                        new StationAggregateResult("Tiny Gamma", 3.0m, 3.0m, 3.0m)
                    },
                    smallResult.Stations.ToArray());
            }
        }
    }

    [TestMethod(DisplayName = "Isolates every structured log event to its owning correlation ID across concurrent sessions.")]
    public async Task ConcurrentCorrelationIdAndLoggingIsolation_TagsEveryEventCorrectly()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

        string[] observedIds = new string[16];
        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async i =>
            {
                string explicitId = $"explicit-worker-{i:D2}";
                await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, explicitId);
                observedIds[i] = session.CorrelationId;

                PipeReader reader = PipeTestHelper.CreateChunkedReader(JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64);
                Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out _));
                await reader.CompleteAsync();
            })
            .ToArray();

        await Task.WhenAll(tasks);

        Assert.AreEqual(16, observedIds.Distinct(StringComparer.Ordinal).Count());
        foreach (string cid in observedIds)
        {
            int[] events = loggerFactory.Entries
                .Where(e => e.Message.Contains(cid))
                .Select(e => e.EventId.Id)
                .OrderBy(id => id)
                .ToArray();
            CollectionAssert.AreEqual(new[] { 1000, 1001, 1004 }, events);
        }
    }

    [TestMethod(DisplayName = "Isolates contrasting configurations across independent factories concurrently without shared mutable state.")]
    public async Task IndependentFactories_ContrastingConfigurations_RemainCompletelyIsolated()
    {
        IWeatherAggregatorFactory fAway = WsasCoreFactory.CreateAggregatorFactory(new MutableTestCoreConfiguration
        {
            InitialCapacity = 2,
            RoundingMode = MidpointRounding.AwayFromZero,
            MaxUniqueStations = 2,
            MaxLineBytes = 256
        });

        IWeatherAggregatorFactory fEven = WsasCoreFactory.CreateAggregatorFactory(new MutableTestCoreConfiguration
        {
            InitialCapacity = 2,
            RoundingMode = MidpointRounding.ToEven,
            MaxUniqueStations = 10,
            MaxLineBytes = 128
        });

        string midpointPayload = JsonlPayloadBuilder.Measurements(
        [
            ("A", 0.0),
            ("A", 0.1),
        ]);

        Task<decimal> tAway = Task.Run(async () =>
        {
            await using IWeatherAggregator s = PipeTestHelper.RequireSession(fAway, "away");
            PipeReader reader = PipeTestHelper.CreateChunkedReader(midpointPayload, 20);
            Assert.IsTrue((await s.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
            await reader.CompleteAsync();
            return result.Stations[0].Mean;
        });

        Task<decimal> tEven = Task.Run(async () =>
        {
            await using IWeatherAggregator s = PipeTestHelper.RequireSession(fEven, "even");
            PipeReader reader = PipeTestHelper.CreateChunkedReader(midpointPayload, 20);
            Assert.IsTrue((await s.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
            await reader.CompleteAsync();
            return result.Stations[0].Mean;
        });

        Assert.AreEqual(0.1m, await tAway);
        Assert.AreEqual(0.0m, await tEven);
    }
}
