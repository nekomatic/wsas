namespace WSAS.Client.IO;

internal interface IClientFileSystem
{
    byte[] ReadAllBytes(string path);

    bool DirectoryExists(string path);

    void CreateDirectory(string path);

    Stream OpenNewWriteStream(string path, int bufferSize);

    void MoveFile(string sourceFileName, string destinationFileName, bool overwrite);

    void DeleteFile(string path);
}
