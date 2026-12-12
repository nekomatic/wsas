namespace WSAS.Client.IO;

internal sealed class SystemClientFileSystem : IClientFileSystem
{
    public static readonly SystemClientFileSystem Instance = new();

    private SystemClientFileSystem()
    {
    }

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public Stream OpenNewWriteStream(string path, int bufferSize) =>
        new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: bufferSize,
            useAsync: true);

    public void MoveFile(string sourceFileName, string destinationFileName, bool overwrite) =>
        File.Move(sourceFileName, destinationFileName, overwrite);

    public void DeleteFile(string path) => File.Delete(path);
}
