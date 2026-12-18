using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using Microsoft.Extensions.Logging;
using WSAS.Common.Abstractions;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Lifecycle;

[TestClass]
public sealed class WeatherAggregationLifecycleTests
{
    [TestMethod(DisplayName = "Processes chunked stations.txt payloads through full factory lifecycle into immutable sorted scale-1 decimals with boundary-only logs.")]
    public async Task FullLifecycle_HappyPathWithExplicitCorrelationId_ProducesExpectedOutputAndLogs()
    {
        var loggerFactory = new RecordingLoggerFactory();
        var config = new MutableTestCoreConfiguration
        {
            InitialCapacity = 8,
            MaxUniqueStations = 1_000
        };
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(config, loggerFactory);
        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-lifecycle-001");
        Assert.AreEqual("req-lifecycle-001", session.CorrelationId);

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

        PipeReader reader = PipeTestHelper.CreateChunkedReader(sb.ToString(), chunkSize: 37);
        Result<AggregationError, AggregationResult> processResult = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(processResult.TryGetValue(out AggregationResult result));
        Assert.AreEqual(expectedLines, result.LinesProcessed);
        Assert.AreEqual(expectedGroups, result.UniqueStations);
        Assert.IsFalse(session.TryGetMetrics(out _));

        for (int i = 0; i < result.Stations.Length; i++)
        {
            StationAggregateResult item = result.Stations[i];
            Assert.AreEqual(-2.0m, item.Min);
            Assert.AreEqual(5.0m, item.Mean);
            Assert.AreEqual(12.0m, item.Max);
            Assert.AreEqual("-2.0", item.Min.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("5.0", item.Mean.ToString(CultureInfo.InvariantCulture));
            Assert.AreEqual("12.0", item.Max.ToString(CultureInfo.InvariantCulture));

            if (i > 0)
            {
                Assert.IsGreaterThan(0, StringComparer.Ordinal.Compare(item.StationName, result.Stations[i - 1].StationName));
            }
        }

        // Explicit double-dispose tests idempotency, EventId 1004 logging, and post-dispose InvalidState.
        // ReSharper disable DisposeOnUsingVariable
        await session.DisposeAsync();
        await session.DisposeAsync();
        // ReSharper restore DisposeOnUsingVariable

        PipeReader postDisposeReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await session.ProcessAsync(postDisposeReader)).TryGetError(out AggregationError postDisposeErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postDisposeErr.Code);
        await postDisposeReader.CompleteAsync();

        RecordedLogEntry[] reqLogs = loggerFactory.Entries.Where(e => e.Message.Contains("req-lifecycle-001")).ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1001, 1004 }, reqLogs.Select(l => l.EventId.Id).ToArray());
    }

    [TestMethod(DisplayName = "Faults session, logs EventId 1002, and rejects post-fault calls on mid-stream errors.")]
    [DataRow("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{bad}\n", AggregationErrorCode.MalformedJson, 2L)]
    [DataRow("\n{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n{\"stationName\":\"Berlin\",\"temperature\":100.0}\n", AggregationErrorCode.InvalidTemperature, 3L)]
    [DataRow("{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}\n{\"stationName\":\"C\",\"temperature\":3.0}\n", AggregationErrorCode.StationCapacityExceeded, 3L)]
    public async Task MidStreamErrors_FaultAndLogCorrelationId(
        string payload,
        AggregationErrorCode expectedCode,
        long expectedLine)
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(
            new MutableTestCoreConfiguration { InitialCapacity = 2, MaxUniqueStations = 2 },
            loggerFactory);
        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-mid-err");

        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, 19);
        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(expectedCode, err.Code);
        Assert.AreEqual(expectedLine, err.LineNumber);

        PipeReader retryReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await session.ProcessAsync(retryReader)).TryGetError(out AggregationError postFaultErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultErr.Code);
        await retryReader.CompleteAsync();

        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();

        int[] eventIds = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-mid-err"))
            .Select(e => e.EventId.Id)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1002, 1004 }, eventIds);
    }

    [TestMethod(DisplayName = "Completes empty and EOL-only streams cleanly through full factory lifecycle with zero records.")]
    [DataRow("")]
    [DataRow("\r\n\n")]
    public async Task EmptyAndEolOnlyLifecycle_CompletesCleanlyWithZeroOutput(string payload)
    {
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory();

        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-empty");
        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, 1);

        Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out AggregationResult result));
        await reader.CompleteAsync();

        Assert.AreEqual(0L, result.LinesProcessed);
        Assert.AreEqual(0, result.UniqueStations);
        Assert.IsTrue(result.Stations.IsEmpty);
    }

    [TestMethod(DisplayName = "Collects core computation metrics with EventIds 1006 and 1007 only when metrics are enabled.")]
    public async Task MetricsEnabledLifecycle_CollectsMetricsAndLogsExpectedSequence()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);
        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-metrics-001", enableMetrics: true);

        Assert.IsFalse(session.TryGetMetrics(out _));

        string payload =
            JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0) +
            JsonlPayloadBuilder.MeasurementLine("Berlin", 4.0) +
            JsonlPayloadBuilder.MeasurementLine("hamburg", 24.0);

        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, chunkSize: 32);
        Result<AggregationError, AggregationResult> processResult = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(processResult.TryGetValue(out AggregationResult result));
        Assert.AreEqual(3L, result.LinesProcessed);
        Assert.AreEqual(2, result.UniqueStations);

        Assert.IsTrue(session.TryGetMetrics(out AggregationMetrics computeMetrics));
        Assert.AreEqual(3L, computeMetrics.RecordsProcessed);
        Assert.AreEqual(2, computeMetrics.UniqueStations);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.PayloadWallMs);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.ParseAndAccumulateMs);
        Assert.IsGreaterThanOrEqualTo(0.0, computeMetrics.AvgRecordNs);

        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();
        Assert.IsFalse(session.TryGetMetrics(out _));

        RecordedLogEntry[] entries = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-metrics-001"))
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1006, 1001, 1007, 1004 }, entries.Select(e => e.EventId.Id).ToArray());
        Assert.AreEqual(LogLevel.Warning, entries.Single(e => e.EventId.Id == 1006).Level);
    }

    [TestMethod(DisplayName = "Reports zero avgRecordNs on empty metrics-enabled streams and hides metrics after mid-stream faults.")]
    public async Task MetricsEnabledLifecycle_EmptyAndFaultedSessions_BehavePredictably()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(loggerFactory);

        await using (IWeatherAggregator emptySession = PipeTestHelper.RequireSession(factory, "req-metrics-empty", enableMetrics: true))
        {
            PipeReader emptyReader = PipeTestHelper.CreateChunkedReader("", 16);
            Assert.IsTrue((await emptySession.ProcessAsync(emptyReader)).TryGetValue(out _));
            await emptyReader.CompleteAsync();

            Assert.IsTrue(emptySession.TryGetMetrics(out AggregationMetrics emptyMetrics));
            Assert.AreEqual(0L, emptyMetrics.RecordsProcessed);
            Assert.AreEqual(0, emptyMetrics.UniqueStations);
            Assert.AreEqual(0.0, emptyMetrics.AvgRecordNs);
        }

        await using (IWeatherAggregator faultedSession = PipeTestHelper.RequireSession(factory, "req-metrics-fault", enableMetrics: true))
        {
            PipeReader badReader = PipeTestHelper.CreateChunkedReader("{bad}\n", 6);
            Assert.IsTrue((await faultedSession.ProcessAsync(badReader)).TryGetError(out _));
            await badReader.CompleteAsync();
            Assert.IsFalse(faultedSession.TryGetMetrics(out _));
        }
    }

    [TestMethod(DisplayName = "Faults session immediately with RecordLimitExceeded and logs EventId 1002 when MaxRecords is exceeded.")]
    public async Task MaxRecordsExceeded_FaultsSessionAndLogs1002()
    {
        var loggerFactory = new RecordingLoggerFactory();
        IWeatherAggregatorFactory factory = WsasCoreFactory.CreateAggregatorFactory(
            new MutableTestCoreConfiguration { MaxRecords = 2 },
            loggerFactory);

        await using IWeatherAggregator session = PipeTestHelper.RequireSession(factory, "req-max-records");

        string payload =
            JsonlPayloadBuilder.MeasurementLine("Hamburg", 12.0) +
            JsonlPayloadBuilder.MeasurementLine("Berlin", 4.0) +
            JsonlPayloadBuilder.MeasurementLine("Oslo", 1.0);

        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, 20);
        Assert.IsTrue((await session.ProcessAsync(reader)).TryGetError(out AggregationError err));
        await reader.CompleteAsync();
        Assert.AreEqual(AggregationErrorCode.RecordLimitExceeded, err.Code);
        Assert.AreEqual(3L, err.LineNumber);

        // ReSharper disable once DisposeOnUsingVariable
        await session.DisposeAsync();

        int[] eventIds = loggerFactory.Entries
            .Where(e => e.Message.Contains("req-max-records"))
            .Select(e => e.EventId.Id)
            .ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1002, 1004 }, eventIds);
    }
}
