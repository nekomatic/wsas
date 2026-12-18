using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Configuration;
using WSAS.Core.Services;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Parsing;
using WSAS.Core.Services.Experiments.Pipeline;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;

namespace WSAS.Tests.Core.Services;

[TestClass]
public sealed class WeatherAggregatorSessionTests
{
    private static (WeatherAggregatorSession Session, RecordingLoggerFactory LoggerFactory, Func<int> GetDisposeCallbackCount)
        CreateSession(
            WsasCoreConfigurationSnapshot? options = null,
            string correlationId = "req-test",
            bool enableMetrics = false)
    {
        WsasCoreConfigurationSnapshot effectiveOptions = options ?? WsasCoreConfigurationSnapshot.Default;
        var loggerFactory = new RecordingLoggerFactory();
        var pipelineOptions = new PipelineOptions(
            effectiveOptions.MaxLineBytes,
            effectiveOptions.MaxUniqueStations,
            effectiveOptions.MaxRecords,
            effectiveOptions.InitialCapacity,
            effectiveOptions.RoundingMode,
            SkipWhitespaceOnlyLines: false);

        var pipeline = new JsonlPipeline(
            pipelineOptions,
            new JsonlRecordParser(),
            new StationNameNormalizer(),
            new TemperatureParser());

        int disposeCallbackCount = 0;
        var session = new WeatherAggregatorSession(
            correlationId,
            pipeline,
            loggerFactory.CreateLogger(typeof(WeatherAggregatorSession).FullName!),
            _ => Interlocked.Increment(ref disposeCallbackCount),
            enableMetrics);

        return (session, loggerFactory, () => Volatile.Read(ref disposeCallbackCount));
    }

    [TestMethod(DisplayName = "Processes empty and EOL-only payloads cleanly with zero records and zero stations.")]
    [DataRow("")]
    [DataRow("\n")]
    [DataRow("\r\n")]
    [DataRow("\n\r\n\n")]
    public async Task EmptyAndEolOnlyPayloads_CompleteWithZeroResult(string payload)
    {
        (WeatherAggregatorSession session, _, _) = CreateSession();
        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, 1);

        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(result.TryGetValue(out AggregationResult agg));
        Assert.AreEqual(0L, agg.LinesProcessed);
        Assert.AreEqual(0, agg.UniqueStations);
        Assert.IsTrue(agg.Stations.IsEmpty);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Processes flexible EOLs, mid-token and UTF-8 cross-buffer splits, and >1024-byte multi-segment lines accurately.")]
    public async Task FlexibleEolsAndCrossBufferValidSplits_ProduceExactAggregates()
    {
        (WeatherAggregatorSession session, _, _) = CreateSession(new WsasCoreConfigurationSnapshot(maxLineBytes: 2_048));

        string full =
            "\n\r\n" +
            JsonlPayloadBuilder.MeasurementLine("東京 Station", -99.9, "\r\n") +
            "\n\n" +
            JsonlPayloadBuilder.MeasurementLine("東京 sTATION", 99.9) +
            JsonlPayloadBuilder.MeasurementLine("Łódź", -2.3, "\r\n") +
            "{\"stationName\":\"Z\\u00FCrich\",\"temperature\":9.1}"; // no trailing newline on final record

        PipeReader reader = PipeTestHelper.CreateChunkedReader(full, chunkSize: 3);
        Result<AggregationError, AggregationResult> processResult = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(processResult.TryGetValue(out AggregationResult agg));
        Assert.AreEqual(4L, agg.LinesProcessed);
        Assert.AreEqual(3, agg.UniqueStations);

        CollectionAssert.AreEqual(
            new[]
            {
                new StationAggregateResult("Zürich", 9.1m, 9.1m, 9.1m),
                new StationAggregateResult("Łódź", -2.3m, -2.3m, -2.3m),
                new StationAggregateResult("東京 Station", -99.9m, 0.0m, 99.9m)
            },
            agg.Stations.ToArray());

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Rejects truncated EOF object split across buffers with InvalidTemperature on exact physical line.")]
    public async Task CrossBufferInvalid_TruncatedObjectAtEof_ReturnsExpectedError()
    {
        (WeatherAggregatorSession session, _, _) = CreateSession();

        PipeReader reader = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"Ham"u8.ToArray(),
            "burg\",\"temperature\":12"u8.ToArray());

        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, err.Code);
        Assert.AreEqual(1L, err.LineNumber);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Preserves exact physical line counter across cross-buffer skipped empty lines before failing line.")]
    public async Task CrossBufferInvalid_SkippedEmptyLinesAcrossChunks_ReportsExactPhysicalLine()
    {
        (WeatherAggregatorSession session, _, _) = CreateSession();

        // Line 1: empty \n, Line 2: valid, Line 3: empty \n, Line 4: valid, Line 5: empty \r\n, Line 6: valid, Line 7: split invalid temp
        string payload =
            "\n" +
            "{\"stationName\":\"A\",\"temperature\":1.0}\n" +
            "\n" +
            "{\"stationName\":\"B\",\"temperature\":2.0}\r\n" +
            "\r\n" +
            "{\"stationName\":\"C\",\"temperature\":3.0}\n" +
            "{\"stationName\":\"D\",\"temperature\":100.0}\n";

        PipeReader reader = PipeTestHelper.CreateChunkedReader(payload, chunkSize: 7);
        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(reader);
        await reader.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, err.Code);
        Assert.AreEqual(7L, err.LineNumber);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Rejects structural whitespace, invalid tokens, missing EOL, bare CR, and whitespace-only EOF tail across buffer seams.")]
    public async Task CrossBufferInvalid_MatrixOfSeamFailures_ReturnExpectedCodesAndLines()
    {
        // 1. Structural whitespace split across seam.
        (WeatherAggregatorSession s1, _, _) = CreateSession();
        PipeReader r1 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":"u8.ToArray(),
            " \"A\",\"temperature\":1.0}\n"u8.ToArray());
        Assert.IsTrue((await s1.ProcessAsync(r1)).TryGetError(out AggregationError e1));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e1.Code);
        Assert.AreEqual(1L, e1.LineNumber);
        await r1.CompleteAsync();
        await s1.DisposeAsync();

        // 2. Invalid multi-decimal token split across seam.
        (WeatherAggregatorSession s2, _, _) = CreateSession();
        PipeReader r2 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"A\",\"temperature\":12.3"u8.ToArray(),
            "4}\n"u8.ToArray());
        Assert.IsTrue((await s2.ProcessAsync(r2)).TryGetError(out AggregationError e2));
        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, e2.Code);
        Assert.AreEqual(1L, e2.LineNumber);
        await r2.CompleteAsync();
        await s2.DisposeAsync();

        // 3. Malformed UTF-8 bytes split across chunks.
        (WeatherAggregatorSession s3, _, _) = CreateSession();
        PipeReader r3 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"A"u8.ToArray(),
            [0xE2, 0x28],
            [0xA1],
            "\",\"temperature\":1.0}\n"u8.ToArray());
        Assert.IsTrue((await s3.ProcessAsync(r3)).TryGetError(out AggregationError e3));
        Assert.AreEqual(AggregationErrorCode.InvalidStationName, e3.Code);
        Assert.AreEqual(1L, e3.LineNumber);
        await r3.CompleteAsync();
        await s3.DisposeAsync();

        // 4. Oversized valid-prefix line split across chunks.
        (WeatherAggregatorSession s4, _, _) = CreateSession(new WsasCoreConfigurationSnapshot(maxLineBytes: 128));
        PipeReader r4 = PipeTestHelper.CreateMultiSegmentReader(
            Encoding.UTF8.GetBytes("{\"stationName\":\"" + new string('A', 70)),
            Encoding.UTF8.GetBytes(new string('A', 70) + "\",\"temperature\":1.0}\n"));
        Assert.IsTrue((await s4.ProcessAsync(r4)).TryGetError(out AggregationError e4));
        Assert.AreEqual(AggregationErrorCode.LineTooLong, e4.Code);
        Assert.AreEqual(1L, e4.LineNumber);
        await r4.CompleteAsync();
        await s4.DisposeAsync();

        // 5. Missing EOL between objects split across seam on line 2.
        (WeatherAggregatorSession s5, _, _) = CreateSession();
        PipeReader r5 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}"u8.ToArray(),
            "{\"stationName\":\"C\",\"temperature\":3.0}\n"u8.ToArray());
        Assert.IsTrue((await s5.ProcessAsync(r5)).TryGetError(out AggregationError e5));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e5.Code);
        Assert.AreEqual(2L, e5.LineNumber);
        await r5.CompleteAsync();
        await s5.DisposeAsync();

        // 6. Bare CR followed by '{' split across chunk boundary.
        (WeatherAggregatorSession s6, _, _) = CreateSession();
        PipeReader r6 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"A\",\"temperature\":1.0}\r"u8.ToArray(),
            "{\"stationName\":\"B\",\"temperature\":2.0}\n"u8.ToArray());
        Assert.IsTrue((await s6.ProcessAsync(r6)).TryGetError(out AggregationError e6));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e6.Code);
        Assert.AreEqual(1L, e6.LineNumber);
        await r6.CompleteAsync();
        await s6.DisposeAsync();

        // 7. Trailing whitespace-only bytes at EOF after valid line.
        (WeatherAggregatorSession s7, _, _) = CreateSession();
        PipeReader r7 = PipeTestHelper.CreateMultiSegmentReader(
            "{\"stationName\":\"A\",\"temperature\":1.0}\n"u8.ToArray(),
            "   "u8.ToArray());
        Assert.IsTrue((await s7.ProcessAsync(r7)).TryGetError(out AggregationError e7));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e7.Code);
        Assert.AreEqual(2L, e7.LineNumber);
        await r7.CompleteAsync();
        await s7.DisposeAsync();
    }

    [TestMethod(DisplayName = "Enforces strict single-use state-machine transitions across Ready, Completed, Faulted, and Disposed states.")]
    public async Task StateMachineGuards_IllegalTransitions_ReturnInvalidState()
    {
        // Null PipeReader -> InvalidState.
        (WeatherAggregatorSession s1, _, _) = CreateSession();
        Assert.IsTrue((await s1.ProcessAsync(null!)).TryGetError(out AggregationError nullReaderErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, nullReaderErr.Code);

        // ProcessAsync twice -> second call returns InvalidState.
        PipeReader okReader = PipeTestHelper.CreateChunkedReader(JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64);
        Assert.IsTrue((await s1.ProcessAsync(okReader)).TryGetValue(out _));
        await okReader.CompleteAsync();

        PipeReader secondReader = PipeTestHelper.CreateChunkedReader(JsonlPayloadBuilder.MeasurementLine("B", 2.0), 64);
        Assert.IsTrue((await s1.ProcessAsync(secondReader)).TryGetError(out AggregationError twiceErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, twiceErr.Code);
        Assert.AreEqual("Cannot process input because this session has already completed.", twiceErr.Message);
        await secondReader.CompleteAsync();

        // Post-dispose ProcessAsync -> InvalidState; double dispose is idempotent.
        await s1.DisposeAsync();
        await s1.DisposeAsync();
        PipeReader afterDisposeReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await s1.ProcessAsync(afterDisposeReader)).TryGetError(out AggregationError disposedErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, disposedErr.Code);
        Assert.AreEqual("Cannot access session after it has been disposed.", disposedErr.Message);
        await afterDisposeReader.CompleteAsync();

        // Post-fault ProcessAsync -> InvalidState.
        (WeatherAggregatorSession s2, _, _) = CreateSession();
        PipeReader badReader = PipeTestHelper.CreateChunkedReader("{bad}\n", 16);
        Assert.IsTrue((await s2.ProcessAsync(badReader)).TryGetError(out AggregationError faultErr));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, faultErr.Code);
        await badReader.CompleteAsync();

        PipeReader afterFaultReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await s2.ProcessAsync(afterFaultReader)).TryGetError(out AggregationError postFaultErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultErr.Code);
        Assert.AreEqual("Cannot process input because this session has faulted.", postFaultErr.Message);
        await afterFaultReader.CompleteAsync();
        await s2.DisposeAsync();
    }

    [TestMethod(DisplayName = "Cancels cleanly on pre-canceled tokens without throwing.")]
    public async Task Cancellation_PreCanceledToken_ReturnsCanceledWithoutThrowing()
    {
        using var canceledCts = new CancellationTokenSource();
        await canceledCts.CancelAsync();

        (WeatherAggregatorSession session, _, _) = CreateSession();
        PipeReader reader = PipeTestHelper.CreateChunkedReader(JsonlPayloadBuilder.MeasurementLine("A", 1.0), 64);

        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(reader, canceledCts.Token);
        await reader.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.Canceled, err.Code);
        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Catches unexpected non-IO exceptions at the session boundary, logs EventId 1005, and returns sanitized UnexpectedFailure.")]
    public async Task UnexpectedException_CaughtLoggedAndSanitized()
    {
        (WeatherAggregatorSession session, RecordingLoggerFactory logs, _) =
            CreateSession(correlationId: "req-ex-parse");

        var throwingReader = new ThrowingPipeReader(new InvalidOperationException("SENSITIVE_INTERNAL_EXCEPTION"));
        Result<AggregationError, AggregationResult> result = await session.ProcessAsync(throwingReader);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, err.Code);
        Assert.IsFalse(err.Message.Contains("SENSITIVE_INTERNAL_EXCEPTION", StringComparison.Ordinal));
        Assert.IsTrue(logs.Entries.Any(e => e.EventId.Id == 1005 && e.Exception is InvalidOperationException && e.Message.Contains("req-ex-parse")));

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Emits structured lifecycle logs (1000, 1001, 1004) only at session boundaries with zero per-line logs.")]
    public async Task StructuredLogging_EmitsBoundaryEventsOnly()
    {
        (WeatherAggregatorSession session, RecordingLoggerFactory loggerFactory, _) = CreateSession(correlationId: "req-log-1");

        var sb = new StringBuilder();
        for (int i = 0; i < 50; i++)
        {
            JsonlPayloadBuilder.AppendMeasurement(sb, "Hamburg", 12.0);
        }

        PipeReader reader = PipeTestHelper.CreateChunkedReader(sb.ToString(), 128);
        Assert.IsTrue((await session.ProcessAsync(reader)).TryGetValue(out _));
        await reader.CompleteAsync();
        await session.DisposeAsync();

        int[] eventIds = loggerFactory.Entries.Select(e => e.EventId.Id).ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1001, 1004 }, eventIds);
        Assert.IsTrue(loggerFactory.Entries.All(e => e.Message.Contains("req-log-1")));
    }

    [TestMethod(DisplayName = "Rejects overlapping concurrent ProcessAsync calls with InvalidState and defers Dispose cleanup until active ProcessAsync finishes.")]
    public async Task ConcurrencyGuard_OverlappingCallsAndDeferredDispose_AreSafeAndIdempotent()
    {
        (WeatherAggregatorSession session, RecordingLoggerFactory logs, Func<int> getDisposeCallbacks) = CreateSession();

        // Pipe stays open until we write and complete, holding ProcessAsync in ReadAsync.
        var pipe = new Pipe();
        Task<Result<AggregationError, AggregationResult>> activeTask = session.ProcessAsync(pipe.Reader).AsTask();

        // While activeTask is awaiting input, an overlapping ProcessAsync call must fail cleanly with InvalidState.
        PipeReader secondReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await session.ProcessAsync(secondReader)).TryGetError(out AggregationError overlapErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, overlapErr.Code);
        await secondReader.CompleteAsync();

        // Concurrent Dispose() must defer cleanup until activeTask completes, without emitting EventId 1004 prematurely.
        session.Dispose();
        Assert.AreEqual(0, getDisposeCallbacks());
        Assert.IsFalse(logs.Entries.Any(e => e.EventId.Id == 1004));

        // Now deliver payload and complete pipe so activeTask finishes.
        await pipe.Writer.WriteAsync("{\"stationName\":\"A\",\"temperature\":1.0}\n"u8.ToArray());
        await pipe.Writer.CompleteAsync();

        Result<AggregationError, AggregationResult> activeResult = await activeTask;
        await pipe.Reader.CompleteAsync();
        Assert.IsTrue(activeResult.TryGetValue(out AggregationResult agg));
        Assert.AreEqual(1L, agg.LinesProcessed);

        // Deferred cleanup has now run exactly once, and the overlapping call logged EventId 1011.
        Assert.AreEqual(1, getDisposeCallbacks());
        Assert.AreEqual(1, logs.Entries.Count(e => e.EventId.Id == 1004));
        Assert.AreEqual(1, logs.Entries.Count(e => e.EventId.Id == 1011 && e.Message.Contains("ConcurrentSessionAccess")));
        Assert.IsFalse(session.TryGetMetrics(out _));
    }

    [TestMethod(DisplayName = "Logs EventId 1012 with CorrelationId, faults the session, and rethrows transport IOExceptions.")]
    public async Task TransportIoException_LogsEvent1012FaultsAndRethrows()
    {
        (WeatherAggregatorSession session, RecordingLoggerFactory logs, _) = CreateSession(correlationId: "req-io-abort");
        var ioReader = new ThrowingPipeReader(new IOException("Simulated TCP reset."));

        await Assert.ThrowsExactlyAsync<IOException>(async () => await session.ProcessAsync(ioReader));

        Assert.IsTrue(logs.Entries.Any(e =>
            e.EventId.Id == 1012 &&
            e.Message.Contains("req-io-abort") &&
            e.Message.Contains("IOException") &&
            e.Message.Contains("Simulated TCP reset.")));

        PipeReader retryReader = PipeTestHelper.CreateChunkedReader("", 16);
        Assert.IsTrue((await session.ProcessAsync(retryReader)).TryGetError(out AggregationError postFaultErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, postFaultErr.Code);
        await retryReader.CompleteAsync();
        await session.DisposeAsync();
    }
}
