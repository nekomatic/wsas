using System.Text;
using WSAS.Client.IO;

namespace WSAS.Client.Tests.Infrastructure;

internal sealed class InMemoryClientFileSystem : IClientFileSystem
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly Dictionary<string, byte[]> _files = new(PathComparer);
    private readonly Dictionary<string, MemoryStream> _openStreams = new(PathComparer);
    private readonly HashSet<string> _directories = new(PathComparer);
    private readonly List<string> _deletedFiles = [];

    public IReadOnlyCollection<string> Directories => _directories;

    public IReadOnlyList<string> DeletedFiles => _deletedFiles;

    public void AddDirectory(string path) => _directories.Add(Normalize(path));

    public void WriteAllText(string path, string contents) => _files[Normalize(path)] = Encoding.UTF8.GetBytes(contents);

    public bool FileExists(string path)
    {
        string key = Normalize(path);
        return _files.ContainsKey(key) || _openStreams.ContainsKey(key);
    }

    public string ReadAllText(string path)
    {
        string key = Normalize(path);
        if (_files.TryGetValue(key, out byte[]? bytes))
            return Encoding.UTF8.GetString(bytes);

        if (_openStreams.TryGetValue(key, out MemoryStream? stream))
            return Encoding.UTF8.GetString(stream.ToArray());

        throw new FileNotFoundException($"In-memory file not found: '{path}'.", path);
    }

    public IReadOnlyList<string> FindFilesByExtension(string extension) =>
        _files.Keys.Concat(_openStreams.Keys)
            .Distinct(PathComparer)
            .Where(path => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    public byte[] ReadAllBytes(string path)
    {
        string key = Normalize(path);
        if (_files.TryGetValue(key, out byte[]? bytes))
            return bytes;

        throw new FileNotFoundException($"In-memory file not found: '{path}'.", path);
    }

    public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

    public void CreateDirectory(string path) => _directories.Add(Normalize(path));

    public Stream OpenNewWriteStream(string path, int bufferSize)
    {
        string key = Normalize(path);
        if (_files.ContainsKey(key) || _openStreams.ContainsKey(key))
            throw new IOException($"File '{path}' already exists.");

        var stream = new MemoryStream();
        _openStreams[key] = stream;
        return stream;
    }

    public void MoveFile(string sourceFileName, string destinationFileName, bool overwrite)
    {
        string srcKey = Normalize(sourceFileName);
        string dstKey = Normalize(destinationFileName);

        byte[] payload;
        if (_openStreams.Remove(srcKey, out MemoryStream? openStream))
        {
            payload = openStream.ToArray();
        }
        else if (_files.Remove(srcKey, out byte[]? existingBytes))
        {
            payload = existingBytes;
        }
        else
        {
            throw new FileNotFoundException($"In-memory source file not found: '{sourceFileName}'.", sourceFileName);
        }

        if (!overwrite && (_files.ContainsKey(dstKey) || _openStreams.ContainsKey(dstKey)))
            throw new IOException($"Destination file '{destinationFileName}' already exists.");

        _files[dstKey] = payload;
    }

    public void DeleteFile(string path)
    {
        string key = Normalize(path);
        bool removed = _openStreams.Remove(key) | _files.Remove(key);
        if (removed)
            _deletedFiles.Add(key);
    }

    private static string Normalize(string path) => Path.GetFullPath(path);
}
