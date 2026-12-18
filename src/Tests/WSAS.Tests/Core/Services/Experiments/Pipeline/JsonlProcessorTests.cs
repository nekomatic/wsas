using System.Buffers;
using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Pipeline;
using WSAS.Core.Services.Experiments.Primitives;
using WSAS.Core.Services.Experiments.Storage;

namespace WSAS.Tests.Core.Services.Experiments.Pipeline;

[TestClass]
public sealed class JsonlProcessorTests
{
    [TestMethod(DisplayName = "Processes multi-segment ReadOnlySequence buffers in a single pass without async overhead.")]
    public void ProcessSequence_MultiSegmentBuffer_AggregatesCorrectly()
    {
        string payload =
            "{\"stationName\":\"hamburg\",\"temperature\":10.0}\r\n" +
            "\n" +
            "{\"stationName\":\"HAMBURG\",\"temperature\":20.0}\n" +
            "{\"stationName\":\"berlin\",\"temperature\":-5.0}";

        ReadOnlySequence<byte> sequence = CreateMultiSegmentSequence(Encoding.UTF8.GetBytes(payload), segmentSize: 5);
        var processor = new JsonlProcessor();

        Result<PipelineError, Unit> result = processor.ProcessSequence(
            in sequence,
            isFinalBlock: true,
            out SequencePosition consumed,
            out SequencePosition examined);

        Assert.IsTrue(result.TryUnwrap(out _, out _));
        Assert.AreEqual(sequence.End, consumed);
        Assert.AreEqual(sequence.End, examined);

        PipelineSummary summary = processor.BuildSummary();
        Assert.AreEqual(3L, summary.LinesProcessed);
        Assert.AreEqual(2, summary.Stations.Length);
        Assert.AreEqual("Berlin", summary.Stations[0].StationName);
        Assert.AreEqual(-5.0m, summary.Stations[0].Mean);
        Assert.AreEqual("Hamburg", summary.Stations[1].StationName);
        Assert.AreEqual(15.0m, summary.Stations[1].Mean);
    }

    [TestMethod(DisplayName = "Processes 1-byte carry-over chunks synchronously through ProcessSequence without losing state.")]
    public void ProcessSequence_OneByteCarryOverChunks_AggregatesAllRecords()
    {
        string payload =
            "\r\n" +
            "   \t\r\n" +
            "{\"stationName\":\"st. john's\",\"temperature\":-1.5}\r\n" +
            "{\"stationName\":\"ST. JOHN'S\",\"temperature\":3.5}\n" +
            "{\"stationName\":\"m\\u00fcnchen\",\"temperature\":0.0}";

        using var stream = new ChunkedReadStream(Encoding.UTF8.GetBytes(payload), maxChunkBytes: 1);
        var processor = new JsonlProcessor();

        Result<PipelineError, PipelineSummary> result = FeedStreamToProcessor(
            processor,
            stream,
            PipelineConstants.DefaultMaxLineBytes,
            readBufferSize: 128);

        Assert.IsTrue(result.TryUnwrap(out PipelineSummary summary, out _));
        Assert.AreEqual(3L, summary.LinesProcessed);
        Assert.AreEqual(2, summary.Stations.Length);
        Assert.AreEqual("München", summary.Stations[0].StationName);
        Assert.AreEqual(0.0m, summary.Stations[0].Mean);
        Assert.AreEqual("St. John's", summary.Stations[1].StationName);
        Assert.AreEqual(1.0m, summary.Stations[1].Mean);
    }

    [TestMethod(DisplayName = "Returns LineTooLong when a valid-prefix line exceeds MaxLineBytes.")]
    public void ProcessSequence_OversizedLine_ReturnsLineTooLong()
    {
        const int maxLineBytes = 24;
        var strictProcessor = new JsonlProcessor(new PipelineOptions(MaxLineBytes: maxLineBytes, MaxUniqueStations: 10, MaxRecords: 10));
        string oversized = "{\"stationName\":\"" + new string('x', 40) + "\",\"temperature\":1.0}\n";
        using var longLineStream = new MemoryStream(Encoding.UTF8.GetBytes(oversized));

        Result<PipelineError, PipelineSummary> longResult = FeedStreamToProcessor(
            strictProcessor,
            longLineStream,
            maxLineBytes,
            readBufferSize: 128);

        Assert.IsFalse(longResult.TryUnwrap(out _, out PipelineError longError));
        Assert.AreEqual(PipelineErrorCode.LineTooLong, longError.Code);
        Assert.AreEqual(1L, longError.LineNumber);
    }

    [TestMethod(DisplayName = "Rejects whitespace-only lines with MalformedJson while still skipping empty EOL lines when SkipWhitespaceOnlyLines is false.")]
    public void ProcessSequence_SkipWhitespaceOnlyLinesFalse_RejectsSpacesLine()
    {
        var options = new PipelineOptions(1024, 100, 100, SkipWhitespaceOnlyLines: false);
        var processor = new JsonlProcessor(options);
        var sequence = new ReadOnlySequence<byte>(Encoding.UTF8.GetBytes("\n   \n{\"stationName\":\"Hamburg\",\"temperature\":1.0}\n"));

        Result<PipelineError, Unit> result = processor.ProcessSequence(in sequence, isFinalBlock: true, out _, out _);

        Assert.IsFalse(result.TryUnwrap(out _, out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.MalformedJson, error.Code);
        Assert.AreEqual(2L, error.LineNumber);
    }

    // Synchronous Stream carry-over test harness driving production JsonlProcessor.ProcessSequence.
    private static Result<PipelineError, PipelineSummary> FeedStreamToProcessor(
        JsonlProcessor processor,
        Stream stream,
        int maxLineBytes,
        int readBufferSize)
    {
        int bufferLength = Math.Max(readBufferSize, maxLineBytes + 2);
        var buffer = new byte[bufferLength];
        int bufferedBytes = 0;

        while (true)
        {
            int bytesRead = stream.Read(buffer, bufferedBytes, buffer.Length - bufferedBytes);
            bool isFinalBlock = bytesRead == 0;
            int totalBytes = bufferedBytes + bytesRead;
            var sequence = new ReadOnlySequence<byte>(buffer, 0, totalBytes);

            if (!processor.ProcessSequence(in sequence, isFinalBlock, out SequencePosition consumed, out _).TryUnwrap(out _, out PipelineError error))
            {
                return error.ToErr<PipelineSummary>();
            }

            if (isFinalBlock)
            {
                return PipelineResult.Ok(processor.BuildSummary());
            }

            int consumedCount = (int)sequence.Slice(0, consumed).Length;
            int remaining = totalBytes - consumedCount;
            if (remaining > 0 && consumedCount > 0)
            {
                buffer.AsSpan(consumedCount, remaining).CopyTo(buffer);
            }

            bufferedBytes = remaining;
        }
    }

    private static ReadOnlySequence<byte> CreateMultiSegmentSequence(byte[] data, int segmentSize)
    {
        BufferSegment? first = null;
        BufferSegment? last = null;

        for (int offset = 0; offset < data.Length; offset += segmentSize)
        {
            int length = Math.Min(segmentSize, data.Length - offset);
            ReadOnlyMemory<byte> memory = data.AsMemory(offset, length);

            if (first is null)
            {
                first = new BufferSegment(memory);
                last = first;
            }
            else
            {
                last = last!.Append(memory);
            }
        }

        return first is null
            ? ReadOnlySequence<byte>.Empty
            : new ReadOnlySequence<byte>(first, 0, last!, last!.Memory.Length);
    }

    private sealed class BufferSegment : ReadOnlySequenceSegment<byte>
    {
        public BufferSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public BufferSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new BufferSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length
            };
            Next = next;
            return next;
        }
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunkBytes) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= data.Length)
            {
                return 0;
            }

            int toCopy = Math.Min(Math.Min(count, maxChunkBytes), data.Length - _offset);
            Buffer.BlockCopy(data, _offset, buffer, offset, toCopy);
            _offset += toCopy;
            return toCopy;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
