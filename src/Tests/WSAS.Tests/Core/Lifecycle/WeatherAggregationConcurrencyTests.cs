using System.Buffers;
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
            MaxUniqueStations = 1_000,
            FlushBatchSize = 4
        });

        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async workerId =>
            {
                StationFixtureGroup group = StationFixtures.AllGroups[workerId];
                string uniqueStation = $"Worker-{workerId:D2}";
                decimal offsetTemp = workerId - 5.0m;

                var sb = new StringBuilder();
                // ReSharper disable once ForCanBeConvertedToForeach
                for (int v = 0; v < group.Variants.Length; v++)
                {
                    JsonlPayloadBuilder.AppendMeasurement(sb, group.Variants[v], workerId);
                }

                JsonlPayloadBuilder.AppendMeasurement(sb, uniqueStation, (double)offsetTemp);

                await using IWeatherAggregator session = factory.Create($"parallel-{workerId}");
                ReadOnlySequence<byte> chunk = StationFixtures.CreateChunkedSequence(sb.ToString(), (workerId % 5) + 3);
                Assert.IsTrue((await session.PushAsync(chunk, isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
                Assert.AreEqual(7L, summary.LinesProcessed);
                Assert.AreEqual(2, summary.UniqueStations);

                var pipe = new Pipe();
                Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
                await pipe.Writer.CompleteAsync();

                IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(session.TryReadResults());
                var actual = new List<StationAggregateResult>();
                await foreach (StationAggregateResult item in stream)
                {
                    actual.Add(item);
                }

                Dictionary<string, StationAggregateResult> map = actual.ToDictionary(r => r.StationName, StringComparer.Ordinal);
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
                await using IWeatherAggregator session = factory.Create($"mixed-{i}");
                if (i % 4 == 0)
                {
                    ReadOnlySequence<byte> badJson = StationFixtures.CreateChunkedSequence(
                        JsonlPayloadBuilder.MeasurementLine("A", 1.0) + "{bad}\n", 5);
                    Assert.IsTrue((await session.PushAsync(badJson, isCompleted: true)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.ParserMalformedJson, err.Code);
                }
                else if (i % 4 == 1)
                {
                    ReadOnlySequence<byte> capExceeded = StationFixtures.CreateChunkedSequence(
                        JsonlPayloadBuilder.Measurements([("A", 1.0), ("B", 2.0), ("C", 3.0), ("D", 4.0)]), 7);
                    Assert.IsTrue((await session.PushAsync(capExceeded, isCompleted: true)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.StationCapacityExceeded, err.Code);
                }
                else if (i % 4 == 2)
                {
                    using var cts = new CancellationTokenSource();
                    await cts.CancelAsync();
                    Assert.IsTrue((await session.PushAsync(ReadOnlySequence<byte>.Empty, false, cts.Token)).TryGetError(out AggregationError err));
                    Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
                }
                else
                {
                    ReadOnlySequence<byte> ok = StationFixtures.CreateChunkedSequence(
                        JsonlPayloadBuilder.MeasurementLine($"Healthy-{i}", 12.5), 4);
                    Assert.IsTrue((await session.PushAsync(ok, isCompleted: true)).TryGetValue(out _));
                    Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
                    Assert.AreEqual(new AggregationSummary(1, 1), summary);
                }
            })
            .ToArray();

        await Task.WhenAll(tasks);
    }

    [TestMethod(DisplayName = "Prevents stale key or stat leakage when reusing ArrayPool buffers across high-to-low cardinality sessions.")]
    public async Task ArrayPoolHygiene_HighToLowReuseCycles_ZeroStaleLeakage()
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
            await using (IWeatherAggregator bigSession = factory.Create($"big-{cycle}"))
            {
                Assert.IsTrue((await bigSession.PushAsync(new ReadOnlySequence<byte>(bigBytes), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await bigSession.CompleteAsync()).TryGetValue(out AggregationSummary bigSummary));
                Assert.AreEqual(550, bigSummary.UniqueStations);
            }

            await using (IWeatherAggregator smallSession = factory.Create($"small-{cycle}"))
            {
                string smallPayload = JsonlPayloadBuilder.Measurements(
                [
                    ("Tiny Alpha", 1.0),
                    ("Tiny Beta", 2.0),
                    ("Tiny Gamma", 3.0),
                ]);
                Assert.IsTrue((await smallSession.PushAsync(StationFixtures.CreateChunkedSequence(smallPayload, 64), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await smallSession.CompleteAsync()).TryGetValue(out AggregationSummary smallSummary));
                Assert.AreEqual(new AggregationSummary(3, 3), smallSummary);

                IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(smallSession.TryReadResults());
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

    [TestMethod(DisplayName = "Isolates every structured log event to its owning correlation ID across concurrent sessions.")]
    public async Task ConcurrentCorrelationIdAndLoggingIsolation_TagsEveryEventCorrectly()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

        string[] observedAutoIds = new string[16];
        Task[] tasks = Enumerable.Range(0, 16)
            .Select(async i =>
            {
                bool useAuto = i % 2 == 0;
                string? explicitId = useAuto ? null : $"explicit-worker-{i:D2}";
                await using IWeatherAggregator session = explicitId is null ? factory.Create() : factory.Create(explicitId);
                string cid = session.CorrelationId;
                observedAutoIds[i] = cid;

                Assert.IsTrue((await session.PushAsync(StationFixtures.CreateChunkedSequence(JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64), isCompleted: true)).TryGetValue(out _));
                Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
                Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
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
            await using IWeatherAggregator s = fAway.Create("away");
            Assert.IsTrue((await s.PushAsync(StationFixtures.CreateChunkedSequence(midpointPayload, 20), isCompleted: true)).TryGetValue(out _));
            Assert.IsTrue((await s.CompleteAsync()).TryGetValue(out _));
            IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(s.TryReadResults());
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
            IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(s.TryReadResults());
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
