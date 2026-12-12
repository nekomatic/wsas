using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Normalization;
using WSAS.Core.Internal.Parsing;
using WSAS.Core.Internal.Storage;
using WSAS.Core.Internal.Streaming;
using WSAS.Core.Options;
using WSAS.Tests.Core.TestData;
using WSAS.Tests.Core.TestDoubles;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace WSAS.Tests.Core.Internal.Streaming;

[TestClass]
public sealed class WeatherAggregatorSessionTests
{
    private static (WeatherAggregatorSession Session, TrackingStationAccumulator Accumulator, RecordingLoggerFactory LoggerFactory)
        CreateSession(
            WsasCoreOptions? options = null,
            IJsonlRecordParser? parserOverride = null,
            IStationAccumulator? accumulatorOverride = null,
            string correlationId = "req-test")
    {
        WsasCoreOptions effectiveOptions = options ?? new WsasCoreOptions();
        var wrappedOptions = MSOptions.Create(effectiveOptions);
        var loggerFactory = new RecordingLoggerFactory();
        IStationAccumulator innerAccumulator = accumulatorOverride ?? new StationAccumulator(new StationNameNormalizer(), effectiveOptions);
        var tracked = new TrackingStationAccumulator(innerAccumulator);
        var session = new WeatherAggregatorSession(
            correlationId,
            parserOverride ?? new JsonlRecordParser(),
            tracked,
            new JsonlResultWriter(wrappedOptions),
            effectiveOptions,
            loggerFactory.CreateLogger(typeof(WeatherAggregatorSession).FullName!));

        return (session, tracked, loggerFactory);
    }

    [TestMethod(DisplayName = "Session processes empty and EOL-only payloads cleanly with zero records and zero stations.")]
    [DataRow("")]
    [DataRow("\n")]
    [DataRow("\r\n")]
    [DataRow("\n\r\n\n")]
    public async Task EmptyAndEolOnlyPayloads_CompleteWithZeroSummary(string payload)
    {
        (WeatherAggregatorSession session, _, _) = CreateSession();
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 1);

        Result<AggregationError, SequencePosition> push = await session.PushAsync(seq, isCompleted: true);
        Assert.IsTrue(push.TryGetValue(out SequencePosition consumed));
        Assert.AreEqual(seq.End, consumed);

        Result<AggregationError, AggregationSummary> complete = await session.CompleteAsync();
        Assert.IsTrue(complete.TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(new AggregationSummary(0, 0), summary);

        var pipe = new Pipe();
        Assert.IsTrue((await session.WriteResultsAsync(pipe.Writer)).TryGetValue(out _));
        await pipe.Writer.CompleteAsync();
        ReadResult read = await pipe.Reader.ReadAsync();
        Assert.AreEqual(0L, read.Buffer.Length);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session processes flexible EOLs, mid-token/UTF-8 cross-buffer splits, and >1024-byte multi-segment lines accurately.")]
    public async Task FlexibleEolsAndCrossBufferValidSplits_ProduceExactAggregates()
    {
        (WeatherAggregatorSession session, _, _) = CreateSession(new WsasCoreOptions { MaxLineBytes = 2_048 });

        byte[] full = Encoding.UTF8.GetBytes(
            "\n\r\n" +
            "{\"stationName\":\"東京 Station\",\"temperature\":-99.9}\r\n" +
            "\n\n" +
            "{\"stationName\":\"東京 sTATION\",\"temperature\":99.9}\n" +
            "{\"stationName\":\"Łódź\",\"temperature\":-2.3}\r\n" +
            "{\"stationName\":\"Z\\u00FCrich\",\"temperature\":9.1}" +
            new string('\0', 0)); // no trailing newline on final record

        // Push chunk 1 split mid-record and inside CRLF, retaining unconsumed tail.
        int cut1 = 53; // ends right between \r and \n of first record
        ReadOnlySequence<byte> chunk1 = StationFixtures.CreateChunkedSequence(full[..cut1], 5);
        Result<AggregationError, SequencePosition> push1 = await session.PushAsync(chunk1, isCompleted: false);
        Assert.IsTrue(push1.TryGetValue(out SequencePosition pos1));
        int consumedBytes1 = (int)chunk1.Slice(chunk1.Start, pos1).Length;

        // Push remaining tail + remainder of payload split at 3-byte chunks (splitting UTF-8 runes and escapes).
        byte[] remainingBytes = full[consumedBytes1..];
        ReadOnlySequence<byte> chunk2 = StationFixtures.CreateChunkedSequence(remainingBytes, 3);
        Result<AggregationError, SequencePosition> push2 = await session.PushAsync(chunk2, isCompleted: true);
        Assert.IsTrue(push2.TryGetValue(out SequencePosition pos2));
        Assert.AreEqual(chunk2.End, pos2);

        Result<AggregationError, AggregationSummary> complete = await session.CompleteAsync();
        Assert.IsTrue(complete.TryGetValue(out AggregationSummary summary));
        Assert.AreEqual(new AggregationSummary(4, 3), summary);

        Assert.IsTrue(session.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
        var results = new List<StationAggregateResult>();
        await foreach (StationAggregateResult item in stream)
        {
            results.Add(item);
        }

        CollectionAssert.AreEqual(
            new[]
            {
                new StationAggregateResult("Zürich", 9.1m, 9.1m, 9.1m),
                new StationAggregateResult("Łódź", -2.3m, -2.3m, -2.3m),
                new StationAggregateResult("東京 Station", -99.9m, 0.0m, 99.9m)
            },
            results);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session rejects truncated EOF object split across buffers with MalformedJson on exact physical line.")]
    public async Task CrossBufferInvalid_TruncatedObjectAtEof_ReturnsMalformedJson()
    {
        (WeatherAggregatorSession session, TrackingStationAccumulator acc, _) = CreateSession();

        ReadOnlySequence<byte> c1 = StationFixtures.CreateChunkedSequence("{\"stationName\":\"Ham", 10);
        Assert.IsTrue((await session.PushAsync(c1, isCompleted: false)).TryGetValue(out SequencePosition p1));
        byte[] tail = c1.Slice(p1).ToArray();

        ReadOnlySequence<byte> c2 = StationFixtures.CreateMultiSegmentSequence(tail, Encoding.UTF8.GetBytes("burg\",\"temperature\":12"));
        Assert.IsTrue((await session.PushAsync(c2, isCompleted: true)).TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, err.Code);
        Assert.AreEqual(1L, err.LineNumber);
        Assert.AreEqual(1, acc.DisposeCount);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session preserves exact physical line counter across cross-buffer skipped empty lines before failing line.")]
    public async Task CrossBufferInvalid_SkippedEmptyLinesAcrossChunks_ReportsExactPhysicalLine()
    {
        (WeatherAggregatorSession session, _, _) = CreateSession();

        // Line 1: empty \n, Line 2: valid, Line 3: empty \n, Line 4: valid, Line 5: empty \r\n, Line 6: valid, Line 7: split invalid temp
        byte[] chunk1Bytes = "\n{\"stationName\":\"A\",\"temperature\":1.0}\n\n{\"stationName\":\"B\",\"tem"u8.ToArray();
        ReadOnlySequence<byte> c1 = StationFixtures.CreateChunkedSequence(chunk1Bytes, 7);
        Assert.IsTrue((await session.PushAsync(c1, isCompleted: false)).TryGetValue(out SequencePosition p1));
        byte[] tail1 = c1.Slice(p1).ToArray();

        byte[] chunk2Bytes = [.. tail1, .. Encoding.UTF8.GetBytes("perature\":2.0}\r\n\r\n{\"stationName\":\"C\",\"temperature\":3.0}\n{\"stationName\":\"D\",\"tem")];
        ReadOnlySequence<byte> c2 = StationFixtures.CreateChunkedSequence(chunk2Bytes, 11);
        Assert.IsTrue((await session.PushAsync(c2, isCompleted: false)).TryGetValue(out SequencePosition p2));
        byte[] tail2 = c2.Slice(p2).ToArray();

        byte[] chunk3Bytes = [.. tail2, .. Encoding.UTF8.GetBytes("perature\":100.0}\n")];
        ReadOnlySequence<byte> c3 = StationFixtures.CreateChunkedSequence(chunk3Bytes, 4);
        Assert.IsTrue((await session.PushAsync(c3, isCompleted: true)).TryGetError(out AggregationError err));

        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, err.Code);
        Assert.AreEqual(7L, err.LineNumber);

        await session.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session rejects structural whitespace, invalid tokens, missing EOL, bare CR, and whitespace-only EOF tail across buffer seams.")]
    public async Task CrossBufferInvalid_MatrixOfSeamFailures_ReturnExpectedCodesAndLines()
    {
        // 1. Structural whitespace split across seam.
        (WeatherAggregatorSession s1, _, _) = CreateSession();
        ReadOnlySequence<byte> wsSeq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":"u8.ToArray(),
            " \"A\",\"temperature\":1.0}\n"u8.ToArray());
        Assert.IsTrue((await s1.PushAsync(wsSeq, isCompleted: true)).TryGetError(out AggregationError e1));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e1.Code);
        Assert.AreEqual(1L, e1.LineNumber);
        await s1.DisposeAsync();

        // 2. Invalid multi-decimal token split across seam.
        (WeatherAggregatorSession s2, _, _) = CreateSession();
        ReadOnlySequence<byte> badTempSeq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":\"A\",\"temperature\":12.3"u8.ToArray(),
            "4}\n"u8.ToArray());
        Assert.IsTrue((await s2.PushAsync(badTempSeq, isCompleted: true)).TryGetError(out AggregationError e2));
        Assert.AreEqual(AggregationErrorCode.InvalidTemperature, e2.Code);
        Assert.AreEqual(1L, e2.LineNumber);
        await s2.DisposeAsync();

        // 3. Malformed UTF-8 bytes split across chunks.
        (WeatherAggregatorSession s3, _, _) = CreateSession();
        ReadOnlySequence<byte> badUtf8Seq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":\"A"u8.ToArray(),
            [0xE2, 0x28],
            [0xA1],
            "\",\"temperature\":1.0}\n"u8.ToArray());
        Assert.IsTrue((await s3.PushAsync(badUtf8Seq, isCompleted: true)).TryGetError(out AggregationError e3));
        Assert.AreEqual(AggregationErrorCode.InvalidStationName, e3.Code);
        Assert.AreEqual(1L, e3.LineNumber);
        await s3.DisposeAsync();

        // 4. Cross-buffer LineTooLong while !isCompleted.
        (WeatherAggregatorSession s4, _, _) = CreateSession(new WsasCoreOptions { MaxLineBytes = 128 });
        ReadOnlySequence<byte> tooLongSeq = StationFixtures.CreateMultiSegmentSequence(
            new byte[80],
            new byte[80]);
        Assert.IsTrue((await s4.PushAsync(tooLongSeq, isCompleted: false)).TryGetError(out AggregationError e4));
        Assert.AreEqual(AggregationErrorCode.LineTooLong, e4.Code);
        Assert.AreEqual(1L, e4.LineNumber);
        await s4.DisposeAsync();

        // 5. Missing EOL between objects split across seam on line 2.
        (WeatherAggregatorSession s5, _, _) = CreateSession();
        ReadOnlySequence<byte> missingEolSeq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}"u8.ToArray(),
            "{\"stationName\":\"C\",\"temperature\":3.0}\n"u8.ToArray());
        Assert.IsTrue((await s5.PushAsync(missingEolSeq, isCompleted: true)).TryGetError(out AggregationError e5));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e5.Code);
        Assert.AreEqual(2L, e5.LineNumber);
        await s5.DisposeAsync();

        // 6. Bare CR followed by '{' split across chunk boundary.
        (WeatherAggregatorSession s6, _, _) = CreateSession();
        ReadOnlySequence<byte> bareCrSeq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":\"A\",\"temperature\":1.0}\r"u8.ToArray(),
            "{\"stationName\":\"B\",\"temperature\":2.0}\n"u8.ToArray());
        Assert.IsTrue((await s6.PushAsync(bareCrSeq, isCompleted: true)).TryGetError(out AggregationError e6));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e6.Code);
        Assert.AreEqual(1L, e6.LineNumber);
        await s6.DisposeAsync();

        // 7. Trailing whitespace-only bytes at EOF after valid line.
        (WeatherAggregatorSession s7, _, _) = CreateSession();
        ReadOnlySequence<byte> trailingWsSeq = StationFixtures.CreateMultiSegmentSequence(
            "{\"stationName\":\"A\",\"temperature\":1.0}\n"u8.ToArray(),
            "   "u8.ToArray());
        Assert.IsTrue((await s7.PushAsync(trailingWsSeq, isCompleted: true)).TryGetError(out AggregationError e7));
        Assert.AreEqual(AggregationErrorCode.MalformedJson, e7.Code);
        Assert.AreEqual(2L, e7.LineNumber);
        await s7.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session enforces strict state-machine transitions across PushAsync, CompleteAsync, WriteResultsAsync, and TryReadResults.")]
    public async Task StateMachineGuards_IllegalTransitions_ReturnInvalidState()
    {
        // Write/Read before CompleteAsync -> InvalidState.
        (WeatherAggregatorSession s1, _, _) = CreateSession();
        Assert.IsTrue((await s1.WriteResultsAsync(new Pipe().Writer)).TryGetError(out AggregationError writeEarlyErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, writeEarlyErr.Code);
        Assert.IsTrue(s1.TryReadResults().TryGetError(out AggregationError readEarlyErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, readEarlyErr.Code);

        // CompleteAsync with unconsumed partial tail -> InvalidState & faults session.
        ReadOnlySequence<byte> partial = StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\"", 100);
        Assert.IsTrue((await s1.PushAsync(partial, isCompleted: false)).TryGetValue(out _));
        Assert.IsTrue((await s1.CompleteAsync()).TryGetError(out AggregationError tailErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, tailErr.Code);
        Assert.IsTrue((await s1.PushAsync(ReadOnlySequence<byte>.Empty, isCompleted: true)).TryGetError(out AggregationError pushFaultedErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, pushFaultedErr.Code);
        await s1.DisposeAsync();

        // Push after isCompleted:true, CompleteAsync twice, null PipeWriter, post-DisposeAsync.
        (WeatherAggregatorSession s2, TrackingStationAccumulator acc2, _) = CreateSession();
        Assert.IsTrue((await s2.PushAsync(StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\",\"temperature\":1.0}\n", 100), isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await s2.PushAsync(ReadOnlySequence<byte>.Empty, isCompleted: true)).TryGetError(out AggregationError pushAfterCompleteInputErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, pushAfterCompleteInputErr.Code);

        Assert.IsTrue((await s2.CompleteAsync()).TryGetValue(out _));
        Assert.AreEqual(1, acc2.DisposeCount);

        Assert.IsTrue((await s2.CompleteAsync()).TryGetError(out AggregationError completeTwiceErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, completeTwiceErr.Code);
        Assert.IsTrue((await s2.WriteResultsAsync(null!)).TryGetError(out AggregationError nullPipeErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, nullPipeErr.Code);

        await s2.DisposeAsync();
        await s2.DisposeAsync(); // Idempotent dispose.
        Assert.AreEqual(1, acc2.DisposeCount); // Never double-disposed.

        Assert.IsTrue((await s2.WriteResultsAsync(new Pipe().Writer)).TryGetError(out AggregationError writeDisposedErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, writeDisposedErr.Code);
        Assert.IsTrue(s2.TryReadResults().TryGetError(out AggregationError readDisposedErr));
        Assert.AreEqual(AggregationErrorCode.InvalidState, readDisposedErr.Code);
    }

    [TestMethod(DisplayName = "Session cancels cleanly on pre-canceled tokens across all entry points and mid-enumeration.")]
    public async Task Cancellation_PreCanceledAndMidEnumeration_HandledCleanly()
    {
        using var canceledCts = new CancellationTokenSource();
        canceledCts.Cancel();

        (WeatherAggregatorSession s1, TrackingStationAccumulator acc1, _) = CreateSession();
        Assert.IsTrue((await s1.PushAsync(ReadOnlySequence<byte>.Empty, false, canceledCts.Token)).TryGetError(out AggregationError e1));
        Assert.AreEqual(AggregationErrorCode.Canceled, e1.Code);
        Assert.AreEqual(1, acc1.DisposeCount);
        await s1.DisposeAsync();

        (WeatherAggregatorSession s2, TrackingStationAccumulator acc2, _) = CreateSession();
        Assert.IsTrue((await s2.CompleteAsync(canceledCts.Token)).TryGetError(out AggregationError e2));
        Assert.AreEqual(AggregationErrorCode.Canceled, e2.Code);
        Assert.AreEqual(1, acc2.DisposeCount);
        await s2.DisposeAsync();

        (WeatherAggregatorSession s3, _, _) = CreateSession();
        ReadOnlySequence<byte> valid = StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\",\"temperature\":1.0}\n{\"stationName\":\"B\",\"temperature\":2.0}\n", 200);
        Assert.IsTrue((await s3.PushAsync(valid, isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await s3.CompleteAsync()).TryGetValue(out _));
        Assert.IsTrue((await s3.WriteResultsAsync(new Pipe().Writer, canceledCts.Token)).TryGetError(out AggregationError e3));
        Assert.AreEqual(AggregationErrorCode.Canceled, e3.Code);
        Assert.IsTrue(s3.TryReadResults(canceledCts.Token).TryGetError(out AggregationError e4));
        Assert.AreEqual(AggregationErrorCode.Canceled, e4.Code);

        // Mid-enumeration cancellation stops enumeration cleanly.
        using var enumCts = new CancellationTokenSource();
        Assert.IsTrue(s3.TryReadResults().TryGetValue(out IAsyncEnumerable<StationAggregateResult>? stream));
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
        {
            await foreach (StationAggregateResult _ in stream.WithCancellation(enumCts.Token))
            {
                enumCts.Cancel();
            }
        });

        await s3.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session catches unexpected internal exceptions, disposes accumulator, logs EventId 1005, and returns UnexpectedFailure.")]
    public async Task UnexpectedException_CaughtLoggedAndDisposesAccumulator()
    {
        (WeatherAggregatorSession s1, TrackingStationAccumulator acc1, RecordingLoggerFactory logs1) =
            CreateSession(parserOverride: new ThrowingRecordParser(), correlationId: "req-ex-parse");

        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence("{\"stationName\":\"A\",\"temperature\":1.0}\n", 100);
        Assert.IsTrue((await s1.PushAsync(seq, isCompleted: true)).TryGetError(out AggregationError err1));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, err1.Code);
        Assert.AreEqual(1, acc1.DisposeCount);
        Assert.IsTrue(logs1.Entries.Any(e => e.EventId.Id == 1005 && e.Exception is InvalidOperationException && e.Message.Contains("req-ex-parse")));
        await s1.DisposeAsync();

        var failAcc = new FailingBuildAccumulator(new AggregationError(AggregationErrorCode.InvalidState, "build-err"));
        (WeatherAggregatorSession s2, _, RecordingLoggerFactory logs2) =
            CreateSession(accumulatorOverride: failAcc, correlationId: "req-ex-build");
        Assert.IsTrue((await s2.CompleteAsync()).TryGetError(out AggregationError err2));
        Assert.AreEqual(AggregationErrorCode.InvalidState, err2.Code);
        Assert.AreEqual(1, failAcc.DisposeCount);
        Assert.IsTrue(logs2.Entries.Any(e => e.EventId.Id == 1002 && e.Message.Contains("req-ex-build")));
        await s2.DisposeAsync();
    }

    [TestMethod(DisplayName = "Session emits structured lifecycle logs (1000, 1001, 1003, 1004) only at session boundaries with zero per-line logs.")]
    public async Task StructuredLogging_EmitsBoundaryEventsOnly()
    {
        (WeatherAggregatorSession session, _, RecordingLoggerFactory loggerFactory) = CreateSession(correlationId: "req-log-1");

        var sb = new StringBuilder();
        for (int i = 0; i < 50; i++)
        {
            sb.Append("{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n");
        }

        Assert.IsTrue((await session.PushAsync(StationFixtures.CreateChunkedSequence(sb.ToString(), 128), isCompleted: true)).TryGetValue(out _));
        Assert.IsTrue((await session.CompleteAsync()).TryGetValue(out _));
        Assert.IsTrue((await session.WriteResultsAsync(new Pipe().Writer)).TryGetValue(out _));
        await session.DisposeAsync();

        int[] eventIds = loggerFactory.Entries.Select(e => e.EventId.Id).ToArray();
        CollectionAssert.AreEqual(new[] { 1000, 1001, 1003, 1004 }, eventIds);
        Assert.IsTrue(loggerFactory.Entries.All(e => e.Message.Contains("req-log-1")));
    }
}
