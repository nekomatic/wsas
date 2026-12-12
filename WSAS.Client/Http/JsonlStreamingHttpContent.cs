using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using WSAS.Client.Data;

namespace WSAS.Client.Http;

internal sealed class JsonlStreamingHttpContent : HttpContent
{
    private const string JsonlMediaType = "application/x-ndjson";

    private readonly RandomMeasurementStreamGenerator _generator;
    private readonly int _chunkBytes;

    public JsonlStreamingHttpContent(RandomMeasurementStreamGenerator generator, int chunkBytes)
    {
        _generator = generator;
        _chunkBytes = chunkBytes;
        Headers.ContentType = new MediaTypeHeaderValue(JsonlMediaType) { CharSet = "utf-8" };
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(
        Stream stream,
        TransportContext? context,
        CancellationToken cancellationToken)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(_chunkBytes);
        try
        {
            while (_generator.HasMore)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesWritten = _generator.WriteNextChunk(buffer.AsSpan(0, _chunkBytes));
                if (bytesWritten == 0)
                    break;

                await stream.WriteAsync(buffer.AsMemory(0, bytesWritten), cancellationToken).ConfigureAwait(false);
            }

            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
