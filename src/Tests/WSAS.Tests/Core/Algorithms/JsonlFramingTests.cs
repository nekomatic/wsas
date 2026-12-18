using System.Buffers;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Core.Algorithms;
using WSAS.Core.Services;
using WSAS.Core.Services.Abstractions;
using WSAS.Tests.Core.TestData;

namespace WSAS.Tests.Core.Algorithms;

[TestClass]
public sealed class JsonlFramingTests
{
    private sealed class RecordingConsumer : IJsonlLineConsumer
    {
        public readonly List<(long PhysicalLine, string LineText)> Lines = [];
        public AggregationError ForcedError { get; init; } = new(AggregationErrorCode.Unknown, string.Empty);
        public long FailOnPhysicalLine { get; init; } = -1;

        public bool TryConsumeLine(
            ReadOnlySpan<byte> lineSpan,
            Span<byte> unescapeScratch,
            long physicalLineNumber,
            out AggregationError error)
        {
            if (ForcedError.Code != AggregationErrorCode.Unknown && physicalLineNumber == FailOnPhysicalLine)
            {
                error = ForcedError;
                return false;
            }

            Lines.Add((physicalLineNumber, Encoding.UTF8.GetString(lineSpan)));
            error = default;
            return true;
        }
    }

    [TestMethod(DisplayName = "Handles empty and EOL-only payloads without dispatching any records.")]
    [DataRow("")]
    [DataRow("\n")]
    [DataRow("\r\n")]
    [DataRow("\n\r\n\n")]
    public void ProcessChunk_EmptyOrEolOnlyPayloads_SkipEmptyLinesAndProcessZeroRecords(string payload)
    {
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 1);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out SequencePosition consumed,
            ref consumer,
            out AggregationError error);

        Assert.IsTrue(ok);
        Assert.AreEqual(default, error);
        Assert.AreEqual(0L, recordsProcessed);
        Assert.IsFalse(hasTail);
        Assert.IsEmpty(consumer.Lines);
        Assert.AreEqual(seq.End, consumed);
    }

    [TestMethod(DisplayName = "Skips leading, consecutive middle, and trailing empty EOL lines while preserving physical line numbers.")]
    public void ProcessChunk_FlexibleEols_SkipsEmptyLinesAndTracksPhysicalLineNumbers()
    {
        string payload = "\n\r\n{\"a\":1}\n\n\r\n{\"b\":2}\r\n{\"c\":3}\n\n";
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 3);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out SequencePosition consumed,
            ref consumer,
            out AggregationError error);

        Assert.IsTrue(ok);
        Assert.AreEqual(default, error);
        Assert.AreEqual(8L, physicalLine);
        Assert.AreEqual(3L, recordsProcessed);
        Assert.IsFalse(hasTail);
        Assert.AreEqual(seq.End, consumed);
        CollectionAssert.AreEqual(
            new[] { (3L, "{\"a\":1}"), (6L, "{\"b\":2}"), (7L, "{\"c\":3}") },
            consumer.Lines);
    }

    [TestMethod(DisplayName = "Strips trailing CR only on LF-terminated lines and preserves bare CR in EOF tail.")]
    public void ProcessChunk_TrailingCr_StrippedOnlyWhenLfTerminated()
    {
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence("{\"a\":1}\r\n{\"b\":2}\r", 2);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out _,
            ref consumer,
            out _);

        Assert.IsTrue(ok);
        CollectionAssert.AreEqual(
            new[] { (1L, "{\"a\":1}"), (2L, "{\"b\":2}\r") },
            consumer.Lines);
    }

    [TestMethod(DisplayName = "Retains incomplete tails across segment splits including CRLF boundary and EOF without newline.")]
    public void ProcessChunk_CrossBufferBoundarySplits_ReassembleCleanly()
    {
        string record1 = JsonlPayloadBuilder.Measurement("東京", 10.0);
        string record2 = JsonlPayloadBuilder.Measurement("Łódź", -2.3);
        byte[] part1 = Encoding.UTF8.GetBytes(record1 + "\r");
        byte[] part2 = Encoding.UTF8.GetBytes("\n\n" + record2);
        byte[] full = [.. part1, .. part2];

        // First push chunk ends right between \r and \n.
        ReadOnlySequence<byte> chunk1 = StationFixtures.CreateMultiSegmentSequence(part1);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        Assert.IsTrue(JsonlFraming.ProcessChunk(
            chunk1,
            isCompleted: false,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out SequencePosition consumed1,
            ref consumer,
            out _));

        Assert.IsTrue(hasTail);
        Assert.AreEqual(0L, recordsProcessed);
        Assert.AreEqual(0L, chunk1.Slice(chunk1.Start, consumed1).Length);

        // Second push supplies full unconsumed tail + part2 split at 1-byte segments, with no trailing newline.
        ReadOnlySequence<byte> chunk2 = StationFixtures.CreateChunkedSequence(full, 1);
        Assert.IsTrue(JsonlFraming.ProcessChunk(
            chunk2,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out SequencePosition consumed2,
            ref consumer,
            out _));

        Assert.IsFalse(hasTail);
        Assert.AreEqual(chunk2.End, consumed2);
        Assert.AreEqual(2L, recordsProcessed);
        Assert.AreEqual(3L, physicalLine);
        CollectionAssert.AreEqual(
            new[]
            {
                (1L, record1),
                (3L, record2)
            },
            consumer.Lines);
    }

    [TestMethod(DisplayName = "Handles multi-segment lines exceeding StackCopyThreshold via pooled array fallback.")]
    public void ProcessChunk_MultiSegmentLineAboveStackThreshold_UsesPooledFallback()
    {
        string longLine = new('a', JsonlFraming.StackCopyThreshold + 250);
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(longLine + "\n", 128);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 2048,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out SequencePosition consumed,
            ref consumer,
            out AggregationError error);

        Assert.IsTrue(ok);
        Assert.AreEqual(default, error);
        Assert.AreEqual(1L, recordsProcessed);
        Assert.AreEqual(seq.End, consumed);
        Assert.AreEqual(longLine, consumer.Lines[0].LineText);
    }

    [TestMethod(DisplayName = "Forwards whitespace-only lines without skipping while preserving exact physical line numbers.")]
    public void ProcessChunk_WhitespaceOnlyLines_ForwardedToConsumer()
    {
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence("\n   \n   ", 2);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var consumer = new RecordingConsumer();

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out _,
            ref consumer,
            out _);

        Assert.IsTrue(ok);
        CollectionAssert.AreEqual(
            new[] { (2L, "   "), (3L, "   ") },
            consumer.Lines);
    }

    [TestMethod(DisplayName = "Rejects oversized complete lines and oversized incomplete tails with LineTooLong.")]
    public void ProcessChunk_LineExceedingMaxLineBytes_ReturnsLineTooLong()
    {
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];

        // Oversized complete line after 2 skipped lines.
        ReadOnlySequence<byte> completeOver = StationFixtures.CreateChunkedSequence("\n\n" + new string('x', 129) + "\n", 50);
        long p1 = 0, r1 = 0;
        bool t1 = false;
        var c1 = new RecordingConsumer();
        bool ok1 = JsonlFraming.ProcessChunk(completeOver, false, 128, scratch, ref p1, ref r1, ref t1, out _, ref c1, out AggregationError err1);

        Assert.IsFalse(ok1);
        Assert.AreEqual(AggregationErrorCode.LineTooLong, err1.Code);
        Assert.AreEqual(3L, err1.LineNumber);

        // Oversized incomplete tail while !isCompleted.
        ReadOnlySequence<byte> incompleteOver = StationFixtures.CreateChunkedSequence("\n" + new string('y', 129), 40);
        long p2 = 0, r2 = 0;
        bool t2 = false;
        var c2 = new RecordingConsumer();
        bool ok2 = JsonlFraming.ProcessChunk(incompleteOver, false, 128, scratch, ref p2, ref r2, ref t2, out _, ref c2, out AggregationError err2);

        Assert.IsFalse(ok2);
        Assert.AreEqual(AggregationErrorCode.LineTooLong, err2.Code);
        Assert.AreEqual(2L, err2.LineNumber);
    }

    [TestMethod(DisplayName = "Halts chunk processing immediately and propagates consumer error when TryConsumeLine fails.")]
    public void ProcessChunk_ConsumerError_HaltsAndReturnsForcedError()
    {
        string payload = JsonlPayloadBuilder.Measurements([("A", 1.0), ("B", 2.0), ("C", 3.0)]);
        ReadOnlySequence<byte> seq = StationFixtures.CreateChunkedSequence(payload, 16);
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];
        long physicalLine = 0;
        long recordsProcessed = 0;
        bool hasTail = false;
        var expectedError = new AggregationError(AggregationErrorCode.ParserInvalidTemperature, "Forced consumer failure", 2L);
        var consumer = new RecordingConsumer
        {
            ForcedError = expectedError,
            FailOnPhysicalLine = 2L
        };

        bool ok = JsonlFraming.ProcessChunk(
            seq,
            isCompleted: true,
            maxLineBytes: 1024,
            scratch,
            ref physicalLine,
            ref recordsProcessed,
            ref hasTail,
            out _,
            ref consumer,
            out AggregationError error);

        Assert.IsFalse(ok);
        Assert.AreEqual(expectedError, error);
        Assert.AreEqual(1L, recordsProcessed);
        Assert.HasCount(1, consumer.Lines);
        Assert.AreEqual(1L, consumer.Lines[0].PhysicalLine);
    }

    [TestMethod(DisplayName = "Accepts payloads up to maxRecords with trailing empty EOL lines and rejects excess records with RecordLimitExceeded before consuming.")]
    public void ProcessChunk_MaxRecordsBoundary_AcceptsExactLimitAndRejectsExcess()
    {
        Span<byte> scratch = stackalloc byte[JsonlRecordParser.ParserMaxEscapedStationNameBytes];

        string atLimitPayload = JsonlPayloadBuilder.Measurements([("A", 1.0), ("B", 2.0)]) + "\n\r\n";
        ReadOnlySequence<byte> atLimitSeq = StationFixtures.CreateChunkedSequence(atLimitPayload, 10);
        long p1 = 0, r1 = 0;
        bool t1 = false;
        var c1 = new RecordingConsumer();
        bool ok1 = JsonlFraming.ProcessChunk(atLimitSeq, true, 1024, maxRecords: 2, scratch, ref p1, ref r1, ref t1, out _, ref c1, out AggregationError err1);

        Assert.IsTrue(ok1);
        Assert.AreEqual(default, err1);
        Assert.AreEqual(2L, r1);
        Assert.HasCount(2, c1.Lines);

        string overLimitPayload = JsonlPayloadBuilder.Measurements([("A", 1.0), ("B", 2.0), ("C", 3.0)]);
        ReadOnlySequence<byte> overLimitSeq = StationFixtures.CreateChunkedSequence(overLimitPayload, 10);
        long p2 = 0, r2 = 0;
        bool t2 = false;
        var c2 = new RecordingConsumer();
        bool ok2 = JsonlFraming.ProcessChunk(overLimitSeq, true, 1024, maxRecords: 2, scratch, ref p2, ref r2, ref t2, out _, ref c2, out AggregationError err2);

        Assert.IsFalse(ok2);
        Assert.AreEqual(AggregationErrorCode.RecordLimitExceeded, err2.Code);
        Assert.AreEqual(3L, err2.LineNumber);
        Assert.AreEqual(2L, r2);
        Assert.HasCount(2, c2.Lines);
    }
}
