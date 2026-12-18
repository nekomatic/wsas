using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Primitives;
using WSAS.Core.Services.Experiments.Configuration;
using WSAS.Core.Services.Experiments.Pipeline;
using WSAS.Core.Services.Experiments.Primitives;
using WSAS.Core.Services.Experiments.Storage;

namespace WSAS.Tests.Core.Services.Experiments.Pipeline;

[TestClass]
public sealed class JsonlPipelineTests
{
    [TestMethod(DisplayName = "Aggregates mixed EOL, blank lines, escaped UTF-8, case variants, and EOF-without-newline into sorted summaries.")]
    public async Task ProcessAsync_MixedFormattingAndEscapes_ProducesExpectedSortedSummary()
    {
        string payload =
            "\n" +
            "   \t \r\n" +
            "{\"stationName\":\"st. john's\",\"temperature\":-5.0}\r\n" +
            "\r\n" +
            "{\"stationName\":\"ST. JOHN'S\",\"temperature\":15.0}\n" +
            "{\"stationName\":\"m\\u00fcnchen\",\"temperature\":10.2}\n" +
            "{\"stationName\":\"MÜNCHEN\",\"temperature\":10.3}\n" +
            "{\"stationName\":\"hamburg\",\"temperature\":12.0}";

        Pipe pipe = new();
        await WriteInChunksAsync(pipe.Writer, Encoding.UTF8.GetBytes(payload), chunkSize: 1024);

        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader);

        Assert.IsTrue(result.TryGetValue(out PipelineSummary summary));
        Assert.AreEqual(5L, summary.LinesProcessed);
        Assert.AreEqual(3, summary.Stations.Length);

        Assert.AreEqual("Hamburg", summary.Stations[0].StationName);
        Assert.AreEqual(12.0m, summary.Stations[0].Min);
        Assert.AreEqual(12.0m, summary.Stations[0].Mean);
        Assert.AreEqual(12.0m, summary.Stations[0].Max);

        Assert.AreEqual("München", summary.Stations[1].StationName);
        Assert.AreEqual(10.2m, summary.Stations[1].Min);
        Assert.AreEqual(10.3m, summary.Stations[1].Mean);
        Assert.AreEqual(10.3m, summary.Stations[1].Max);

        Assert.AreEqual("St. John's", summary.Stations[2].StationName);
        Assert.AreEqual(-5.0m, summary.Stations[2].Min);
        Assert.AreEqual(5.0m, summary.Stations[2].Mean);
        Assert.AreEqual(15.0m, summary.Stations[2].Max);
    }

    [TestMethod(DisplayName = "Reassembles records accurately when PipeReader chunks split mid-token, mid-UTF-8, and mid-CRLF.")]
    public async Task ProcessAsync_TinyFragmentedChunks_AggregatesWithoutDataLoss()
    {
        string payload =
            "{\"stationName\":\"rio de janeiro\",\"temperature\":25.5}\r\n" +
            "{\"stationName\":\"RIO DE JANEIRO\",\"temperature\":30.5}\n" +
            "{\"stationName\":\"zürich\",\"temperature\":-2.5}\r\n" +
            "{\"stationName\":\"Z\\u00dcRICH\",\"temperature\":-7.5}";

        byte[] bytes = Encoding.UTF8.GetBytes(payload);
        Pipe pipe = new();

        Task writerTask = WriteInChunksAsync(pipe.Writer, bytes, chunkSize: 3);

        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader);
        await writerTask;

        Assert.IsTrue(result.TryGetValue(out PipelineSummary summary));
        Assert.AreEqual(4L, summary.LinesProcessed);
        Assert.AreEqual(2, summary.Stations.Length);

        Assert.AreEqual("Rio De Janeiro", summary.Stations[0].StationName);
        Assert.AreEqual(25.5m, summary.Stations[0].Min);
        Assert.AreEqual(28.0m, summary.Stations[0].Mean);
        Assert.AreEqual(30.5m, summary.Stations[0].Max);

        Assert.AreEqual("Zürich", summary.Stations[1].StationName);
        Assert.AreEqual(-7.5m, summary.Stations[1].Min);
        Assert.AreEqual(-5.0m, summary.Stations[1].Mean);
        Assert.AreEqual(-2.5m, summary.Stations[1].Max);
    }

    [TestMethod(DisplayName = "Returns empty summary when the PipeReader stream contains no records.")]
    public async Task ProcessAsync_EmptyStream_ReturnsEmptySummary()
    {
        Pipe pipe = new();
        await pipe.Writer.CompleteAsync();

        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader);

        Assert.IsTrue(result.TryGetValue(out PipelineSummary summary));
        Assert.AreEqual(0L, summary.LinesProcessed);
        Assert.AreEqual(0, summary.Stations.Length);
    }

    [TestMethod(DisplayName = "Fails fast with LineTooLong when an incomplete chunk with valid prefix exceeds MaxLineBytes.")]
    public async Task ProcessAsync_OversizedPartialLine_ReturnsLineTooLong()
    {
        var options = new PipelineOptions(MaxLineBytes: 32, MaxUniqueStations: 100, MaxRecords: 100);
        var pipeline = new JsonlPipeline(options);

        Pipe pipe = new();
        byte[] oversized = Encoding.UTF8.GetBytes("{\"stationName\":\"" + new string('a', 64));

        await pipe.Writer.WriteAsync(oversized);
        await pipe.Writer.FlushAsync();

        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.LineTooLong, error.Code);
        Assert.AreEqual(1L, error.LineNumber);
    }

    [TestMethod(DisplayName = "Enforces MaxUniqueStations and MaxRecords limits through Result errors.")]
    public async Task ProcessAsync_ExceedsStationOrRecordLimit_ReturnsConfiguredLimitError()
    {
        string twoStations =
            "{\"stationName\":\"Alpha\",\"temperature\":1.0}\n" +
            "{\"stationName\":\"Beta\",\"temperature\":2.0}\n";

        // Station limit exceeded
        Pipe stationPipe = new();
        await WriteInChunksAsync(stationPipe.Writer, Encoding.UTF8.GetBytes(twoStations), chunkSize: 1024);
        var stationLimited = new JsonlPipeline(new PipelineOptions(MaxLineBytes: 1024, MaxUniqueStations: 1, MaxRecords: 100));
        Result<PipelineError, PipelineSummary> stationResult = await stationLimited.ProcessAsync(stationPipe.Reader);

        Assert.IsTrue(stationResult.TryGetError(out PipelineError stationError));
        Assert.AreEqual(PipelineErrorCode.StationLimitExceeded, stationError.Code);
        Assert.AreEqual(2L, stationError.LineNumber);

        // Record limit exceeded
        Pipe recordPipe = new();
        await WriteInChunksAsync(recordPipe.Writer, Encoding.UTF8.GetBytes(twoStations), chunkSize: 1024);
        var recordLimited = new JsonlPipeline(new PipelineOptions(MaxLineBytes: 1024, MaxUniqueStations: 100, MaxRecords: 1));
        Result<PipelineError, PipelineSummary> recordResult = await recordLimited.ProcessAsync(recordPipe.Reader);

        Assert.IsTrue(recordResult.TryGetError(out PipelineError recordError));
        Assert.AreEqual(PipelineErrorCode.RecordLimitExceeded, recordError.Code);
        Assert.AreEqual(2L, recordError.LineNumber);
    }

    [TestMethod(DisplayName = "Propagates parser and temperature validation failures with exact line numbers without throwing.")]
    public async Task ProcessAsync_InvalidRecordOnLaterLine_ReturnsErrorWithAccurateLineNumber()
    {
        string payload =
            "{\"stationName\":\"Hamburg\",\"temperature\":12.0}\n" +
            "\n" +
            "{\"stationName\":\"Berlin\",\"temperature\":100.5}\n";

        Pipe pipe = new();
        await WriteInChunksAsync(pipe.Writer, Encoding.UTF8.GetBytes(payload), chunkSize: 1024);

        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.InvalidTemperature, error.Code);
        Assert.AreEqual(3L, error.LineNumber);
    }

    [TestMethod(DisplayName = "Returns Canceled Result error instead of throwing when CancellationToken is canceled.")]
    public async Task ProcessAsync_CanceledToken_ReturnsCanceledError()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Pipe pipe = new();
        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(pipe.Reader, cts.Token);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.Canceled, error.Code);
    }

    [TestMethod(DisplayName = "Converts underlying PipeReader IOException into StreamReadFailed Result error without throwing.")]
    public async Task ProcessAsync_UnderlyingIoException_ReturnsStreamReadFailed()
    {
        using var failingStream = new FailingReadStream();
        PipeReader reader = PipeReader.Create(failingStream);

        var pipeline = new JsonlPipeline();
        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(reader);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.StreamReadFailed, error.Code);
    }

    [TestMethod(DisplayName = "Returns InternalInvariantViolation when ProcessAsync receives a null PipeReader.")]
    public async Task ProcessAsync_NullPipeReader_ReturnsInternalInvariantViolation()
    {
        var pipeline = new JsonlPipeline();

        Result<PipelineError, PipelineSummary> result = await pipeline.ProcessAsync(null!);

        Assert.IsTrue(result.TryGetError(out PipelineError error));
        Assert.AreEqual(PipelineErrorCode.InternalInvariantViolation, error.Code);
    }

    private static async Task WriteInChunksAsync(PipeWriter writer, byte[] data, int chunkSize)
    {
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, data.Length - offset);
            await writer.WriteAsync(data.AsMemory(offset, count));
            await writer.FlushAsync();
        }

        await writer.CompleteAsync();
    }

    private sealed class FailingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position
        {
            get => 0;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("Simulated stream read failure.");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(new IOException("Simulated async stream read failure."));
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
