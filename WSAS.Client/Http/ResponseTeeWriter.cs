using System.Buffers;
using System.Text;

namespace WSAS.Client.Http;

internal sealed class ResponseTeeWriter : IAsyncDisposable
{
    private const int ReadBufferBytes = 16_384;

    private readonly string? _finalPath;
    private readonly string? _tempPath;
    private FileStream? _fileStream;
    private bool _committed;

    private ResponseTeeWriter(string? finalPath, string? tempPath, FileStream? fileStream)
    {
        _finalPath = finalPath;
        _tempPath = tempPath;
        _fileStream = fileStream;
    }

    public static ResponseTeeWriter Open(string? outputFilePath)
    {
        if (outputFilePath is null)
            return new ResponseTeeWriter(null, null, null);

        string? parentDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        string tempPath = $"{outputFilePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var fileStream = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: ReadBufferBytes,
            useAsync: true);

        return new ResponseTeeWriter(outputFilePath, tempPath, fileStream);
    }

    public async Task CopyResponseAsync(Stream responseStream, TextWriter stdout, CancellationToken cancellationToken)
    {
        byte[] byteBuffer = ArrayPool<byte>.Shared.Rent(ReadBufferBytes);
        char[] charBuffer = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(ReadBufferBytes));
        Decoder decoder = Encoding.UTF8.GetDecoder();

        try
        {
            while (true)
            {
                int bytesRead = await responseStream.ReadAsync(byteBuffer.AsMemory(0, ReadBufferBytes), cancellationToken)
                    .ConfigureAwait(false);
                if (bytesRead == 0)
                    break;

                if (_fileStream is not null)
                    await _fileStream.WriteAsync(byteBuffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);

                int charsDecoded = decoder.GetChars(byteBuffer, 0, bytesRead, charBuffer, 0, flush: false);
                if (charsDecoded > 0)
                    await stdout.WriteAsync(charBuffer.AsMemory(0, charsDecoded), cancellationToken).ConfigureAwait(false);
            }

            int trailingChars = decoder.GetChars([], 0, 0, charBuffer, 0, flush: true);
            if (trailingChars > 0)
                await stdout.WriteAsync(charBuffer.AsMemory(0, trailingChars), cancellationToken).ConfigureAwait(false);

            await stdout.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (_fileStream is not null && _finalPath is not null && _tempPath is not null)
            {
                await _fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                await _fileStream.DisposeAsync().ConfigureAwait(false);
                _fileStream = null;

                File.Move(_tempPath, _finalPath, overwrite: true);
                _committed = true;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(byteBuffer);
            ArrayPool<char>.Shared.Return(charBuffer);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_fileStream is not null)
        {
            await _fileStream.DisposeAsync().ConfigureAwait(false);
            _fileStream = null;
        }

        if (!_committed && _tempPath is not null)
        {
            try
            {
                File.Delete(_tempPath);
            }
            catch
            {
                // Best-effort cleanup of incomplete temp output on cancellation or error.
            }
        }
    }
}
