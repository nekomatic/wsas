using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.DependencyInjection;
using WSAS.Core.Options;
using WSAS.Core.Services.Abstractions;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationLifecycleTests
{
    private static void AddTrackingAccumulatorFactory(ServiceCollection services)
    {
        services.AddSingleton<TrackingStationAccumulatorFactory>(sp => new TrackingStationAccumulatorFactory(
            sp.GetRequiredService<IStationNameNormalizer>(),
            sp.GetRequiredService<IOptions<WsasCoreOptions>>()));
        services.AddSingleton<IStationAccumulatorFactory>(sp => sp.GetRequiredService<TrackingStationAccumulatorFactory>());
    }

    private static async Task PushInChunksAsync(IWeatherAggregator session, string payload, int chunkSize)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        int offset = 0;
        byte[] pending = [];

        while (offset < bytes.Length)
        {
            int take = Math.Min(chunkSize, bytes.Length - offset);
            byte[] slice = bytes.AsSpan(offset, take).ToArray();
            offset += take;
            bool isFinal = offset == bytes.Length;

            ReadOnlySequence<byte> seq = pending.Length == 0
                ? new ReadOnlySequence<byte>(slice)
                : StationFixtures.CreateMultiSegmentSequence(pending, slice);

            Result<AggregationError, SequencePosition> pushResult = await session.PushAsync(seq, isFinal);
            Assert.IsTrue(pushResult.TryGetValue(out SequencePosition consumed));
            pending = seq.Slice(consumed).ToArray();
        }

        Assert.IsEmpty(pending);
    }

    [TestMethod(DisplayName = "Processes chunked stations.txt payloads through full DI lifecycle into sorted JSONL and scale-1 decimals with boundary-only logs.")]
    public async Task FullLifecycle_HappyPathWithExplicitCorrelationId_ProducesExpectedOutputAndLogs()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 8;
            o.MaxUniqueStations = 1_000;
            o.FlushBatchSize = 16;
        });

        await using ServiceProvider provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        await using IWeatherAggregator session = factory.Create("req-lifecycle-001");
        Assert.AreEqual("req-lifecycle-001", session.CorrelationId);

        // Build payload with all baked-in station fixture groups interleaved with flexible EOLs.
        int expectedGroups = StationFixtures.AllGroups.Length;
        long expectedLines = StationFixtures.AllGroups.Sum(g => (long)g.Variants.Length);
        var sb = new StringBuilder();
        sb.Append("\r\n\n");
        foreach (StationFixtureGroup group in StationFixtures.AllGroups)
        {
            for (int v = 0; v < group.Variants.Length; v++)
            {
                double temp = (v % 2 == 0) ? 12.0 : -2.0;
                JsonlPayloadBuilder.AppendMeasurement(sb, group.Variants[v], temp, v % 3 == 0 ? "\r\n\n" : "\n");
            }
        }

        await PushInChunksAsync(session, sb.ToString(), chunkSize: 37);

        Result<AggregationError, AggregationSummary> complete = await session.CompleteAsync();
        Assert.IsTrue(complete.TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(expectedLines, summary.LinesProcessed);
        Assert.AreEqual(expectedGroups, summary.UniqueStations);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();

        using var sr = new StreamReader(pipe.Reader.AsStream(), Encoding.UTF8);
        string jsonl = await sr.ReadToEndAsync();
        string[] outputLines = jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(expectedGroups, outputLines);

        // Verify TryReadResults produces matching sorted order and scale-1 decimal values (mean = (12.0 * 3 + -2.0 * 3) / 6 = 5.0).
        IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(session.TryReadResults());
        var results = new List<StationAggregateResult>();
        await foreach (StationAggregateResult item in stream)
        {
            results.Add(item);
        }

        Assert.HasCount(expectedGroups, results);
        for (int i = 0; i < results.Count; i++)
        {
            Assert.AreEqual(-2.0m, results[i].Min);
            Assert.AreEqual(5.0m, results[i].Mean);
            Assert.AreEqual(12.0m, results[i].Max);
            Assert.AreEqual("-2.0", results[i].Min.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("5.0", results[i].Mean.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("12.0", results[i].Max.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual(JsonlPayloadBuilder.Aggregate(results[i].StationName, -2.0, 5.0, 12.0), outputLines[i]);

            if (i > 0)
            {
                Assert.IsGreaterThan(0, StringComparer.Ordinal.Compare(results[i].StationName, results[i - 1].StationName));
            }
        }

        // Explicit double-dispose tests idempotency, EventId 1004 logging, and post-dispose InvalidState while keeping await using leak-safety.
        // ReSharper disable DisposeOnUsingVariable
        await session.DisposeAsync();
        await session.DisposeAsync(); // Idempotent second dispose.
        // ReSharper restore DisposeOnUsingVariable

        Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetError(out AggregationError postDisposeErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postDisposeErr.Code);

        RecordedLogEntry[] reqLogs = loggerFactory.Entries.Where(e => e.Message.Contains("req-lifecycle-001")).ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1001, 1003, 1004 }, reqLogs.Select(l => l.EventId.Id).ToArray());
    }

    [TestMethod(DisplayName = "Propagates auto-generated correlation IDs consistently through complete lifecycle logs.")]
    public async Task AutoGeneratedCorrelationIds_PropagateAcrossFullLifecycle()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore();

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        await using IWeatherAggregator s1 = factory.Create();
        await using IWeatherAggregator s2 = factory.Create("   ");

        Assert.AreEqual("wsas-1", s1.CorrelationId);
        Assert.AreEqual("wsas-2", s2.CorrelationId);

        foreach (IWeatherAggregator session in new[] { s1, s2 })
        {
            await PushInChunksAsync(session, JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0), 100);
            Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
            await session.DisposeAsync();

            int[] ids = loggerFactory.Entries
                .Where(e => e.Message.Contains(session.CorrelationId))
                .Select(e => e.EventId.Id)
                .ToArray();
            CollectionAssert.AreEqual(new[] { 1000, 1001, 1003, 1004 }, ids);
        }
    }

    [TestMethod(DisplayName = "Disposes the underlying StationAccumulator immediately on CompleteAsync before WriteResultsAsync without double-disposal.")]
    public async Task CompleteAsync_DisposesAccumulatorBeforeWriteResultsAsync()
    {
        var services = new ServiceCollection();
        services.AddWsasCore();
        AddTrackingAccumulatorFactory(services);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        TrackingStationAccumulatorFactory trackingFactory = provider.GetRequiredService<TrackingStationAccumulatorFactory>();

        await using IWeatherAggregator session = factory.Create("req-early-dispose");
        TrackingStationAccumulator tracked = trackingFactory.Created.Single();
        Assert.AreEqual(0, tracked.DisposeCount);

        await PushInChunksAsync(session, JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0), 64);
        Assert.AreEqual(0, tracked.DisposeCount);

        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
        Assert.AreEqual(1, tracked.DisposeCount);

        Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
        Assert.AreEqual(1, tracked.DisposeCount);

        // Explicit DisposeAsync() is required here to assert DisposeCount == 1 before scope exit while keeping await using leak-safety.
        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();
        Assert.AreEqual(1, tracked.DisposeCount);
    }

    [TestMethod(DisplayName = "Faults session, disposes accumulator immediately, logs EventId 1002, and rejects post-fault calls on mid-stream errors.")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{bad}\n", AggregationErrorCode.MalformedJson, 2L)]
    [DataRow("\n{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{\"stationName\":\"Berlin\",\"temperature\":100.0}\n", AggregationErrorCode.InvalidTemperature, 3L)]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}\n{\"stationName\":\"C\",\"temperature\":3.0}\n", AggregationErrorCode.StationCapacityExceeded, 3L)]
    public async Task MidStreamErrors_FaultDisposeAndLogCorrelationId(
        string payload,
        AggregationErrorCode expectedCode,
        long expectedLine)
    {
        var loggerFactory = new RecordingLoggerFactory();

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 2;
            o.MaxUniqueStations = 2;
        });
        AddTrackingAccumulatorFactory(services);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        TrackingStationAccumulatorFactory trackingFactory = provider.GetRequiredService<TrackingStationAccumulatorFactory>();
        await using IWeatherAggregator session = factory.Create("req-mid-err");
        TrackingStationAccumulator tracked = trackingFactory.Created.Single();

        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 19);
        Result<AggregationError, SequencePosition> push = await session.PushAsync(seq, isCompleted: true);

        Assert.IsTrue(push.TryGetError(out AggregationError err));
        Assert.AreEqual(expectedCode, err.Code);
        Assert.AreEqual(expectedLine, err.LineNumber);
        Assert.AreEqual(1, tracked.DisposeCount);

        Assert.IsTrue((await session.CompleteAsync()).TryGetError(out AggregationError postFaultCompleteErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultCompleteErr.Code);

        // Explicit DisposeAsync() is required here to assert DisposeCount == 1 and EventId 1004 before scope exit while keeping await using leak-safety.
        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();
        Assert.AreEqual(1, tracked.DisposeCount);

        int[] eventIds = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-mid-err"))
            .Select(e => e.EventId.Id)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1002, 1004 }, eventIds);
    }

    [TestMethod(DisplayName = "Disposes pooled resources cleanly without exceptions when canceled across PushAsync, CompleteAsync, and WriteResultsAsync.")]
    public async Task CancellationLifecycle_CleansUpAcrossAllBoundaries()
    {
        var services = new ServiceCollection();
        services.AddWsasCore();
        AddTrackingAccumulatorFactory(services);

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        TrackingStationAccumulatorFactory trackingFactory = provider.GetRequiredService<TrackingStationAccumulatorFactory>();
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();

        await using (IWeatherAggregator sPush = factory.Create("req-cancel-push"))
        {
            Assert.IsTrue((await sPush.PushAsync(ReadOnlySequence<byte>.Empty, false, canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory.Created.Last().DisposeCount);
        }

        await using (IWeatherAggregator sComplete = factory.Create("req-cancel-complete"))
        {
            await PushInChunksAsync(sComplete, JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64);
            Assert.IsTrue((await sComplete.CompleteAsync(canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory.Created.Last().DisposeCount);
        }

        await using (IWeatherAggregator sWrite = factory.Create("req-cancel-write"))
        {
            await PushInChunksAsync(sWrite, JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64);
            Assert.IsTrue((await sWrite.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue((await sWrite.WriteResultsAsync(new Pipe().Writer, canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory.Created.Last().DisposeCount);
        }
    }

    [TestMethod(DisplayName = "Completes empty and EOL-only streams cleanly through full DI lifecycle with zero records and zero JSONL output bytes.")]
    [DataRow("")]
    [DataRow("\r\n\n")]
    public async Task EmptyAndEolOnlyLifecycle_CompletesCleanlyWithZeroOutput(string payload)
    {
        var services = new ServiceCollection();
        services.AddWsasCore();
        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        await using IWeatherAggregator session = factory.Create("req-empty");
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 1);

        Assert.IsTrue((await session.PushAsync(seq, isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(new AggregationSummary(0, 0), summary);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        Assert.AreEqual(0L, read.Buffer.Length);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();

        IAsyncEnumerable<StationAggregateResult> stream = ResultAssertions.RequireOk(session.TryReadResults());
        int itemCount = 0;
        await foreach (StationAggregateResult _ in stream)
        {
            itemCount++;
        }

        Assert.AreEqual(0, itemCount);
    }
}
