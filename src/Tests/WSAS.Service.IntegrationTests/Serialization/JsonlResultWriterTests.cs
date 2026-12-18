using System.Collections.Immutable;
using System.IO.Pipelines;
using System.Text;
using WSAS.Common.Errors;
using WSAS.Common.Models;
using WSAS.Common.Primitives;
using WSAS.Service.Serialization;

namespace WSAS.Service.IntegrationTests.Serialization;

[TestClass]
public sealed class JsonlResultWriterTests
{
    [TestMethod(DisplayName = "Emits compact sorted JSONL lines preserving mandatory single decimal digits, -0.0 normalization, and literal UTF-8 characters.")]
    public async Task WriteAsync_ValidAggregates_EmitsExactCompactUtf8Jsonl()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 4);
        ImmutableArray<StationAggregateResult> entries =
        [
            new("A\"B\\C", -99.9m, -0.0m, 12.0m),
            new("Brașov", -0.1m, 0.0m, 0.1m),
            new("Zürich", 5.0m, 12.0m, 99.9m),
            new("Київ", -15.0m, -2.3m, 9.1m),
            new("東京 Station", 0.0m, 92.0m, 92.0m)
        ];

        var pipe = new Pipe();
        Result<AggregationError, Unit> result = await writer.WriteAsync(entries, pipe.Writer);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetValue(out _));

        await using var readerStream = pipe.Reader.AsStream();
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

    [TestMethod(DisplayName = "Flushes cleanly with zero bytes when aggregates array is empty.")]
    public async Task WriteAsync_EmptyAggregates_WritesZeroBytes()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 256);
        var pipe = new Pipe();

        Result<AggregationError, Unit> result = await writer.WriteAsync(ImmutableArray<StationAggregateResult>.Empty, pipe.Writer);
        await pipe.Writer.CompleteAsync();

        Assert.IsTrue(result.TryGetValue(out _));
        ReadResult read = await pipe.Reader.ReadAsync();
        Assert.AreEqual(0L, read.Buffer.Length);
        pipe.Reader.AdvanceTo(read.Buffer.End);
        await pipe.Reader.CompleteAsync();
    }

    [TestMethod(DisplayName = "Flushes incrementally according to FlushBatchSize without deadlocking under pipe backpressure.")]
    public async Task WriteAsync_SmallFlushBatchAndBackpressurePipe_StreamsIncrementally()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 2);
        ImmutableArray<StationAggregateResult> entries = Enumerable.Range(1, 7)
            .Select(i => new StationAggregateResult($"Station-{i:D2}", -10.0m, 0.0m, 10.0m))
            .ToImmutableArray();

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

    [TestMethod(DisplayName = "Returns Canceled when CancellationToken is canceled prior to or during flushing.")]
    public async Task WriteAsync_CanceledToken_ReturnsCanceledWithoutThrowing()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 256);
        var pipe = new Pipe();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        ImmutableArray<StationAggregateResult> single = [new("Hamburg", 1.0m, 1.0m, 1.0m)];

        Result<AggregationError, Unit> preCanceled = await writer.WriteAsync(single, pipe.Writer, cts.Token);
        Assert.IsTrue(preCanceled.TryGetError(out AggregationError err1));
        Assert.AreEqual(AggregationErrorCode.Canceled, err1.Code);

        var pipe2 = new Pipe();
        pipe2.Writer.CancelPendingFlush();
        Result<AggregationError, Unit> flushCanceled = await writer.WriteAsync(single, pipe2.Writer, CancellationToken.None);
        Assert.IsTrue(flushCanceled.TryGetError(out AggregationError err2));
        Assert.AreEqual(AggregationErrorCode.Canceled, err2.Code);
    }

    [TestMethod(DisplayName = "Completes gracefully with Ok when downstream PipeReader completes early.")]
    public async Task WriteAsync_ReaderCompletedEarly_ReturnsOk()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 1);
        var pipe = new Pipe();
        await pipe.Reader.CompleteAsync();

        ImmutableArray<StationAggregateResult> entries =
        [
            new("Hamburg", 1.0m, 1.0m, 1.0m),
            new("Berlin", 2.0m, 2.0m, 2.0m)
        ];

        Result<AggregationError, Unit> result = await writer.WriteAsync(entries, pipe.Writer);
        Assert.IsTrue(result.TryGetValue(out _));
    }

    [TestMethod(DisplayName = "Returns InvalidState when output PipeWriter is null.")]
    public async Task WriteAsync_NullOutputPipeWriter_ReturnsInvalidState()
    {
        var writer = new JsonlResultWriter(flushBatchSize: 16);

        Result<AggregationError, Unit> result = await writer.WriteAsync(ImmutableArray<StationAggregateResult>.Empty, null!);

        Assert.IsTrue(result.TryGetError(out AggregationError err));
        Assert.AreEqual(AggregationErrorCode.InvalidState, err.Code);
    }
}
