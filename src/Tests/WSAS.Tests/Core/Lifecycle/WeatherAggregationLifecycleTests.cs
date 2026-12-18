using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core;
using WSAS.Core.Configuration;
using WSAS.Core.Services;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationLifecycleTests
{
    private static (IWeatherAggregatorFactory Factory, TrackingStationAccumulatorFactory TrackingFactory) CreateTrackedFactory(
        WsasCoreConfigurationSnapshot? configuration = null,
        ILoggerFactory? loggerFactory = null)
    {
        WsasCoreConfigurationSnapshot snapshot = configuration ?? WsasCoreConfigurationSnapshot.Default;
        var trackingFactory = new TrackingStationAccumulatorFactory(new StationNameNormalizer(), snapshot);
        var factory = new WeatherAggregatorFactory(
            new JsonlRecordParser(),
            trackingFactory,
            new JsonlResultWriter(snapshot),
            snapshot,
            loggerFactory ?? NullLoggerFactory.Instance);
        return (factory, trackingFactory);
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

    [TestMethod(DisplayName = "Processes chunked stations.txt payloads through full factory lifecycle into sorted JSONL and scale-1 decimals with boundary-only logs.")]
    public async Task FullLifecycle_HappyPathWithExplicitCorrelationId_ProducesExpectedOutputAndLogs()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var config = new MutableTestCoreConfiguration
        {
            InitialCapacity = 8,
            MaxUniqueStations = 1_000,
            FlushBatchSize = 16
        };
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(config, loggerFactory);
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

        Assert.IsFalse(session.TryGetMetrics(out _));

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
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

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
        (IWeatherAggregatorFactory factory, TrackingStationAccumulatorFactory trackingFactory) = CreateTrackedFactory();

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
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{bad}\n", AggregationErrorCode.ParserMalformedJson, 2L)]
    [DataRow("\n{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{\"stationName\":\"Berlin\",\"temperature\":100.0}\n", AggregationErrorCode.ParserInvalidTemperature, 3L)]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}\n{\"stationName\":\"C\",\"temperature\":3.0}\n", AggregationErrorCode.StationCapacityExceeded, 3L)]
    public async Task MidStreamErrors_FaultDisposeAndLogCorrelationId(
        string payload,
        AggregationErrorCode expectedCode,
        long expectedLine)
    {
        var loggerFactory = new RecordingLoggerFactory();
        (IWeatherAggregatorFactory factory, TrackingStationAccumulatorFactory trackingFactory) = CreateTrackedFactory(
            new WsasCoreConfigurationSnapshot(initialCapacity: 2, maxUniqueStations: 2),
            loggerFactory);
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
        (IWeatherAggregatorFactory factory, TrackingStationAccumulatorFactory trackingFactory) = CreateTrackedFactory();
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

    [TestMethod(DisplayName = "Completes empty and EOL-only streams cleanly through full factory lifecycle with zero records and zero JSONL output bytes.")]
    [DataRow("")]
    [DataRow("\r\n\n")]
    public async Task EmptyAndEolOnlyLifecycle_CompletesCleanlyWithZeroOutput(string payload)
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory();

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

    [TestMethod(DisplayName = "Collects computation and response metrics with EventIds 1006, 1007, and 1008 only when metrics are enabled.")]
    public async Task MetricsEnabledLifecycle_CollectsMetricsAndLogsExpectedSequence()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);
        await using IWeatherAggregator session = factory.Create("req-metrics-001", enableMetrics: true);

        Assert.IsFalse(session.TryGetMetrics(out _));

        string payload =
            JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0) +
            JsonlPayloadBuilder.MeasurementLine("Berlin", 4.0) +
            JsonlPayloadBuilder.MeasurementLine("hamburg", 24.0);

        await PushInChunksAsync(session, payload, chunkSize: 32);

        Result<AggregationError, AggregationSummary> complete = await session.CompleteAsync();
        Assert.IsTrue(complete.TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(3L, summary.LinesProcessed);
        Assert.AreEqual(2, summary.UniqueStations);

        Assert.IsTrue(session.TryGetMetrics(out AggregationMetrics computeMetrics));
        Assert.AreEqual(3L, computeMetrics.RecordsProcessed);
        Assert.AreEqual(2, computeMetrics.UniqueStations);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.PayloadWallMs);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.ParseAndAccumulateMs);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.AvgRecordNs);
        Assert.IsNull(computeMetrics.ResponseGenerationMs);
        Assert.IsNull(computeMetrics.TotalSessionMs);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(session.TryGetMetrics(out AggregationMetrics fullMetrics));
        Assert.IsNotNull(fullMetrics.ResponseGenerationMs);
        Assert.IsNotNull(fullMetrics.TotalSessionMs);
        Assert.IsGreaterThanOrEqualTo(0.0, fullMetrics.ResponseGenerationMs.Value);
        Assert.IsGreaterThanOrEqualTo(0.0, fullMetrics.TotalSessionMs.Value);

        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();
        Assert.IsFalse(session.TryGetMetrics(out _));

        RecordedLogEntry[] entries = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-metrics-001"))
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1006, 1001, 1007, 1003, 1008, 1004 }, entries.Select(e => e.EventId.Id).ToArray());
        Assert.AreEqual(LogLevel.Warning, entries.Single(e => e.EventId.Id == 1006).Level);
    }

    [TestMethod(DisplayName = "Reports zero avgRecordNs on empty metrics-enabled streams and hides metrics after mid-stream faults.")]
    public async Task MetricsEnabledLifecycle_EmptyAndFaultedSessions_BehavePredictably()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

        await using (IWeatherAggregator emptySession = factory.Create("req-metrics-empty", enableMetrics: true))
        {
            Assert.IsTrue((await emptySession.PushAsync(ReadOnlySequence<byte>.Empty, isCompleted: true)).TryGetValue(out _));
            Assert.IsTrue((await emptySession.CompleteAsync()).TryGetValue(out _));
            Assert.IsTrue((await emptySession.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
            Assert.IsTrue(emptySession.TryGetMetrics(out AggregationMetrics emptyMetrics));
            Assert.AreEqual(0L, emptyMetrics.RecordsProcessed);
            Assert.AreEqual(0, emptyMetrics.UniqueStations);
            Assert.AreEqual(0.0, emptyMetrics.AvgRecordNs);
            Assert.IsNotNull(emptyMetrics.ResponseGenerationMs);
            Assert.IsNotNull(emptyMetrics.TotalSessionMs);
        }

        await using (IWeatherAggregator faultedSession = factory.Create("req-metrics-fault", enableMetrics: true))
        {
            ReadOnlySequence<byte> badSeq = StationFixtures.CreateChunkedSequence("{bad}\n", 6);
            Assert.IsTrue((await faultedSession.PushAsync(badSeq, isCompleted: true)).TryGetError(out _));
            Assert.IsFalse(faultedSession.TryGetMetrics(out _));
        }
    }

    [TestMethod(DisplayName = "Faults session immediately with RecordLimitExceeded, disposes accumulator, and logs EventId 1002 when MaxRecords is exceeded.")]
    public async Task MaxRecordsExceeded_FaultsSessionDisposesAccumulatorAndLogs1002()
    {
        var loggerFactory = new RecordingLoggerFactory();
        (IWeatherAggregatorFactory factory, TrackingStationAccumulatorFactory trackingFactory) = CreateTrackedFactory(
            new WsasCoreConfigurationSnapshot(maxRecords: 2),
            loggerFactory);

        await using IWeatherAggregator session = factory.Create("req-max-records");
        TrackingStationAccumulator tracked = trackingFactory.Created.Single();

        string payload =
            JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0) +
            JsonlPayloadBuilder.MeasurementLine("Berlin", 4.0) +
            JsonlPayloadBuilder.MeasurementLine("Oslo", 1.0);

        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 20);
        Assert.IsTrue((await session.PushAsync(seq, isCompleted: true)).TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.RecordLimitExceeded, err.Code);
        Assert.AreEqual(3L, err.LineNumber);
        Assert.AreEqual(1, tracked.DisposeCount);

        Assert.IsTrue((await session.CompleteAsync()).TryGetError(out AggregationError postFaultErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultErr.Code);

        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();
        Assert.AreEqual(1, tracked.DisposeCount);

        int[] eventIds = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-max-records"))
            .Select(e => e.EventId.Id)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1002, 1004 }, eventIds);
    }
}
