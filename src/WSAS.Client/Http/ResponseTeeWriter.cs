using System.Buffers;
using System.Text;
using WSAS.Client.IO;

namespace WSAS.Client.Http;

internal sealed class ResponseTeeWriter : IAsyncDisposable
{
    private const int ReadBufferBytes = 16_384;

    private readonly IClientFileSystem _fileSystem;
    private readonly string? _finalPath;
    private readonly string? _tempPath;
    private Stream? _fileStream;
    private bool _committed;

    private ResponseTeeWriter(IClientFileSystem fileSystem, string? finalPath, string? tempPath, Stream? fileStream)
    {
        _fileSystem = fileSystem;
        _finalPath = finalPath;
        _tempPath = tempPath;
        _fileStream = fileStream;
    }

    public static ResponseTeeWriter Open(string? outputFilePath, IClientFileSystem? fileSystem = null)
    {
        IClientFileSystem fs = fileSystem ?? SystemClientFileSystem.Instance;
        if (outputFilePath is null)
            return new ResponseTeeWriter(fs, null, null, null);

        string? parentDir = Path.GetDirectoryName(outputFilePath);
        if (!string.IsNullOrEmpty(parentDir))
            fs.CreateDirectory(parentDir);

        string tempPath = $"{outputFilePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        Stream fileStream = fs.OpenNewWriteStream(tempPath, ReadBufferBytes);

        return new ResponseTeeWriter(fs, outputFilePath, tempPath, fileStream);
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

                _fileSystem.MoveFile(_tempPath, _finalPath, overwrite: true);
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
                _fileSystem.DeleteFile(_tempPath);
            }
            catch
            {
                // Best-effort cleanup of incomplete temp output on cancellation or error.
            }
        }
    }
}
