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
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Options;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationLifecycleTests
{
    private static async Task PushInChunksAsync(IWeatherAggregator session, string payload, int chunkSize)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        int offset = 0;
        byte[] pending = [];

        while (offset < bytes.Length)
        {
            int take = System.Math.Min(chunkSize, bytes.Length - offset);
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

    [TestMethod(DisplayName = "Full DI-composed request lifecycle processes chunked stations.txt payloads into sorted JSONL and scale-1 decimals with boundary-only logs.")]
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

        // Build payload with all 106 station groups (6 variants each = 636 lines), interleaved with flexible EOLs.
        var sb = new StringBuilder();
        sb.Append("\r\n\n");
        foreach (StationFixtureGroup group in StationFixtures.AllGroups)
        {
            for (int v = 0; v < group.Variants.Length; v++)
            {
                string temp = (v % 2 == 0) ? "12.0" : "-2.0";
                sb.Append($"{{\"stationName\":\"{group.Variants[v]}\",\"temperature\":{temp}}}");
                sb.Append(v % 3 == 0 ? "\r\n\n" : "\n");
            }
        }

        await PushInChunksAsync(session, sb.ToString(), chunkSize: 37);

        Result<AggregationError, AggregationSummary> complete = await session.CompleteAsync();
        Assert.IsTrue(complete.TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(636L, summary.LinesProcessed);
        Assert.AreEqual(106, summary.UniqueStations);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();

        using var sr = new StreamReader(pipe.Reader.AsStream(), Encoding.UTF8);
        string jsonl = await sr.ReadToEndAsync();
        string[] outputLines = jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(106, outputLines);

        // Verify TryReadResults produces matching sorted order and scale-1 decimal values (mean = (12.0 * 3 + -2.0 * 3) / 6 = 5.0).
        Assert.IsTrue(session.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
        var results = new List<StationAggregateResult>();
        await foreach (StationAggregateResult item in stream)
        {
            results.Add(item);
        }

        Assert.HasCount(106, results);
        for (int i = 0; i < results.Count; i++)
        {
            Assert.AreEqual(-2.0m, results[i].Min);
            Assert.AreEqual(5.0m, results[i].Mean);
            Assert.AreEqual(12.0m, results[i].Max);
            Assert.AreEqual("-2.0", results[i].Min.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("5.0", results[i].Mean.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("12.0", results[i].Max.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual($"{{\"stationName\":{System.Text.Json.JsonSerializer.Serialize(results[i].StationName, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })},\"min\":-2.0,\"mean\":5.0,\"max\":12.0}}", outputLines[i]);

            if (i > 0)
            {
                Assert.IsGreaterThan(0, StringComparer.Ordinal.Compare(results[i].StationName, results[i - 1].StationName));
            }
        }

        await session.DisposeAsync();
        await session.DisposeAsync(); // Idempotent second dispose.

        Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetError(out AggregationError postDisposeErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postDisposeErr.Code);

        RecordedLogEntry[] reqLogs = loggerFactory.Entries.Where(e => e.Message.Contains("req-lifecycle-001")).ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1001, 1003, 1004 }, reqLogs.Select(l => l.EventId.Id).ToArray());
    }

    [TestMethod(DisplayName = "Auto-generated correlation IDs propagate consistently through complete lifecycle logs.")]
    public async Task AutoGeneratedCorrelationIds_PropagateAcrossFullLifecycle()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore();

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        using IWeatherAggregator s1 = factory.Create();
        using IWeatherAggregator s2 = factory.Create("   ");

        Assert.AreEqual("wsas-1", s1.CorrelationId);
        Assert.AreEqual("wsas-2", s2.CorrelationId);

        foreach (IWeatherAggregator session in new[] { s1, s2 })
        {
            await PushInChunksAsync(session, "{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n", 100);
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

    [TestMethod(DisplayName = "CompleteAsync disposes the underlying StationAccumulator immediately before WriteResultsAsync without double-disposal.")]
    public async Task CompleteAsync_DisposesAccumulatorBeforeWriteResultsAsync()
    {
        TrackingStationAccumulatorFactory? trackingFactory = null;
        var services = new ServiceCollection();
        services.AddWsasCore();
        services.AddSingleton<IStationAccumulatorFactory>(sp =>
        {
            trackingFactory = new TrackingStationAccumulatorFactory(
                sp.GetRequiredService<IStationNameNormalizer>(),
                sp.GetRequiredService<IOptions<WsasCoreOptions>>());
            return trackingFactory;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();

        await using IWeatherAggregator session = factory.Create("req-early-dispose");
        TrackingStationAccumulator tracked = trackingFactory!.Created.Single();
        Assert.AreEqual(0, tracked.DisposeCount);

        await PushInChunksAsync(session, "{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n", 64);
        Assert.AreEqual(0, tracked.DisposeCount);

        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
        Assert.AreEqual(1, tracked.DisposeCount);

        Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
        Assert.AreEqual(1, tracked.DisposeCount);

        await session.DisposeAsync();
        Assert.AreEqual(1, tracked.DisposeCount);
    }

    [TestMethod(DisplayName = "Mid-stream validation and capacity failures fault the session, dispose accumulator immediately, log EventId 1002, and reject post-fault calls.")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{bad}\n", AggregationErrorCode.MalformedJson, 2L)]
    [DataRow("\n{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{\"stationName\":\"Berlin\",\"temperature\":100.0}\n", AggregationErrorCode.InvalidTemperature, 3L)]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}\n{\"stationName\":\"C\",\"temperature\":3.0}\n", AggregationErrorCode.StationCapacityExceeded, 3L)]
    public async Task MidStreamErrors_FaultDisposeAndLogCorrelationId(
        string payload,
        AggregationErrorCode expectedCode,
        long expectedLine)
    {
        var loggerFactory = new RecordingLoggerFactory();
        TrackingStationAccumulatorFactory? trackingFactory = null;

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddWsasCore(o =>
        {
            o.InitialCapacity = 2;
            o.MaxUniqueStations = 2;
        });
        services.AddSingleton<IStationAccumulatorFactory>(sp =>
        {
            trackingFactory = new TrackingStationAccumulatorFactory(
                sp.GetRequiredService<IStationNameNormalizer>(),
                sp.GetRequiredService<IOptions<WsasCoreOptions>>());
            return trackingFactory;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        await using IWeatherAggregator session = factory.Create("req-mid-err");
        TrackingStationAccumulator tracked = trackingFactory!.Created.Single();

        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 19);
        Result<AggregationError, SequencePosition> push = await session.PushAsync(seq, isCompleted: true);

        Assert.IsTrue(push.TryGetError(out AggregationError err));
        Assert.AreEqual(expectedCode, err.Code);
        Assert.AreEqual(expectedLine, err.LineNumber);
        Assert.AreEqual(1, tracked.DisposeCount);

        Assert.IsTrue((await session.CompleteAsync()).TryGetError(out AggregationError postFaultCompleteErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultCompleteErr.Code);

        await session.DisposeAsync();
        Assert.AreEqual(1, tracked.DisposeCount);

        int[] eventIds = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-mid-err"))
            .Select(e => e.EventId.Id)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1002, 1004 }, eventIds);
    }

    [TestMethod(DisplayName = "Cancellation across PushAsync, CompleteAsync, and WriteResultsAsync disposes pooled resources cleanly without exceptions.")]
    public async Task CancellationLifecycle_CleansUpAcrossAllBoundaries()
    {
        TrackingStationAccumulatorFactory? trackingFactory = null;
        var services = new ServiceCollection();
        services.AddWsasCore();
        services.AddSingleton<IStationAccumulatorFactory>(sp =>
        {
            trackingFactory = new TrackingStationAccumulatorFactory(
                sp.GetRequiredService<IStationNameNormalizer>(),
                sp.GetRequiredService<IOptions<WsasCoreOptions>>());
            return trackingFactory;
        });

        await using ServiceProvider provider = services.BuildServiceProvider();
        IWeatherAggregatorFactory factory = provider.GetRequiredService<IWeatherAggregatorFactory>();
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();

        await using (IWeatherAggregator sPush = factory.Create("req-cancel-push"))
        {
            Assert.IsTrue((await sPush.PushAsync(ReadOnlySequence<byte>.Empty, false, canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory!.Created.Last().DisposeCount);
        }

        await using (IWeatherAggregator sComplete = factory.Create("req-cancel-complete"))
        {
            await PushInChunksAsync(sComplete, "{\"stationName\":\"A\",\"temperature\":1.0}\n", 64);
            Assert.IsTrue((await sComplete.CompleteAsync(canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory!.Created.Last().DisposeCount);
        }

        await using (IWeatherAggregator sWrite = factory.Create("req-cancel-write"))
        {
            await PushInChunksAsync(sWrite, "{\"stationName\":\"A\",\"temperature\":1.0}\n", 64);
            Assert.IsTrue((await sWrite.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue((await sWrite.WriteResultsAsync(new Pipe().Writer, canceledCts.Token)).TryGetError(out AggregationError err));
            Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
            Assert.AreEqual(1, trackingFactory!.Created.Last().DisposeCount);
        }
    }

    [TestMethod(DisplayName = "Empty and EOL-only streams complete cleanly through the full DI lifecycle with zero records and zero JSONL output bytes.")]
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

        Assert.IsTrue(session.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
        int itemCount = 0;
        await foreach (StationAggregateResult _ in stream)
        {
            itemCount++;
        }

        Assert.AreEqual(0, itemCount);
        await session.DisposeAsync();
    }
}
