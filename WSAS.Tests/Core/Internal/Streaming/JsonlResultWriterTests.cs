using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Primitives;
using WSAS.Core.Internal.Models;
using WSAS.Core.Internal.Streaming;
using WSAS.Core.Options;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace WSAS.Tests.Core.Internal.Streaming;

[TestClass]
public sealed class JsonlResultWriterTests
{
    [TestMethod(DisplayName = "WriteAsync emits compact sorted JSONL lines preserving mandatory single decimal digits and literal UTF-8 characters.")]
    public async Task WriteAsync_ValidAggregates_EmitsExactCompactUtf8Jsonl()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions { FlushBatchSize = 4 }));
        StationAggregateEntry[] entries =
        [
            new("A\"B\\C", -999, 0, 120),
            new("Brașov", -1, 0, 1),
            new("Zürich", 50, 120, 999),
            new("Київ", -150, -23, 91),
            new("東京 Station", 0, 920, 920)
        ];

        var pipe = new Pipe();
        Result<AggregationError, Unit> result = await writer.WriteAsync(entries, pipe.Writer);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetValue(out _));

        using var readerStream = pipe.Reader.AsStream();
        using var sr = new StreamReader(readerStream, Encoding.UTF8);
        string output = await sr.ReadToEndAsync();

        string expected =
            "{\"stationName\":\"A\\\"B\\\\C\",\"min\":-99.9,\"mean\":0.0,\"max\":12.0}\n" +
            "{\"stationName\":\"Brașov\",\"min\":-0.1,\"mean\":0.0,\"max\":0.1}\n" +
            "{\"stationName\":\"Zürich\",\"min\":5.0,\"mean\":12.0,\"max\":99.9}\n" +
            "{\"stationName\":\"Київ\",\"min\":-15.0,\"mean\":-2.3,\"max\":9.1}\n" +
            "{\"stationName\":\"東京 Station\",\"min\":0.0,\"mean\":92.0,\"max\":92.0}\n";

        Assert.AreEqual(expected, output);
    }

    [TestMethod(DisplayName = "WriteAsync flushes cleanly with zero bytes when aggregates span is empty.")]
    public async Task WriteAsync_EmptyAggregates_WritesZeroBytes()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions()));
        var pipe = new Pipe();

        Result<AggregationError, Unit> result = await writer.WriteAsync(ReadOnlyMemory<StationAggregateEntry>.Empty, pipe.Writer);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetValue(out _));
        ReadResult read = await pipe.Reader.ReadAsync();
        Assert.AreEqual(0L, read.Buffer.Length);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();
    }

    [TestMethod(DisplayName = "WriteAsync flushes incrementally according to FlushBatchSize without deadlocking under backpressure.")]
    public async Task WriteAsync_SmallFlushBatchAndBackpressurePipe_StreamsIncrementally()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions { FlushBatchSize = 2 }));
        StationAggregateEntry[] entries = Enumerable.Range(1, 7)
            .Select(i => new StationAggregateEntry($"Station-{i:D2}", -100, 0, 100))
            .ToArray();

        // Low pause threshold would deadlock if writer did not flush increments matching FlushBatchSize while reader drains.
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 128, resumeWriterThreshold: 64));

        var readChunks = new List<byte>();
        Task readerTask = Task.Run(async () =>
        {
            while (true)
            {
                ReadResult res = await pipe.Reader.ReadAsync();
                foreach (ReadOnlyMemory<byte> seg in res.Buffer)
                {
                    readChunks.AddRange(seg.ToArray());
                }

                pipe.Reader.AdvanceTo(res.Buffer.End);
                if (res.IsCompleted)
                {
                    break;
                }
            }
            await pipe.Reader.CompleteAsync();
        });

        Result<AggregationError, Unit> writeResult = await writer.WriteAsync(entries, pipe.Writer);
        await pipe.Writer.CompleteAsync();
        await readerTask;

        Assert.IsTrue(writeResult.TryGetValue(out _));
        string[] lines = Encoding.UTF8.GetString(readChunks.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(7, lines);
    }

    [TestMethod(DisplayName = "WriteAsync returns Canceled when CancellationToken is canceled prior to or during flushing.")]
    public async Task WriteAsync_CanceledToken_ReturnsCanceledWithoutThrowing()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions()));
        var pipe = new Pipe();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Result<AggregationError, Unit> preCanceled = await writer.WriteAsync(
            new[] { new StationAggregateEntry("Hamburg", 10, 10, 10) },
            pipe.Writer,
            cts.Token);

        Assert.IsTrue(preCanceled.TryGetError(out AggregationError err1));
        Assert.AreEqual(AggregationErrorCode.Canceled, err1.Code);

        // Mid-write pending flush cancellation.
        var pipe2 = new Pipe();
        pipe2.Writer.CancelPendingFlush();
        Result<AggregationError, Unit> flushCanceled = await writer.WriteAsync(
            new[] { new StationAggregateEntry("Hamburg", 10, 10, 10) },
            pipe2.Writer);

        Assert.IsTrue(flushCanceled.TryGetError(out AggregationError err2));
        Assert.AreEqual(AggregationErrorCode.Canceled, err2.Code);
    }

    [TestMethod(DisplayName = "WriteAsync completes gracefully with Ok when downstream PipeReader completes early.")]
    public async Task WriteAsync_ReaderCompletedEarly_ReturnsOk()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions { FlushBatchSize = 1 }));
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();

        StationAggregateEntry[] entries =
        [
            new("Hamburg", 10, 10, 10),
            new("Berlin", 20, 20, 20)
        ];

        Result<AggregationError, Unit> result = await writer.WriteAsync(entries, pipe.Writer);

        Assert.IsTrue(result.TryGetValue(out _));
    }

    [TestMethod(DisplayName = "WriteAsync returns UnexpectedFailure when an entry contains out-of-range temperature tenths.")]
    public async Task WriteAsync_OutOfRangeEntryTenths_ReturnsUnexpectedFailure()
    {
        var writer = new JsonlResultWriter(MSOptions.Create(new WsasCoreOptions()));
        var pipe = new Pipe();

        Result<AggregationError, Unit> result = await writer.WriteAsync(
            new[] { new StationAggregateEntry("Hamburg", -1000, 0, 10) },
            pipe.Writer);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.UnexpectedFailure, err.Code);
    }
}
