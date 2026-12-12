using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Providers;

// The device's storage, whose writes of one file fail, as a full disk's would; the rest goes to the disk
internal class FailingWriteStorageProvider(string failingFileName) : IStorageProvider
{
    private readonly FileSystemStorageProvider _fileSystemStorageProvider = new();

    public string? Read(string filePath)
    {
        return _fileSystemStorageProvider.Read(filePath);
    }

    public void Write(string filePath, string content)
    {
        if (Path.GetFileName(filePath) == failingFileName)
            throw new IOException("Test: the file cannot be written.");

        _fileSystemStorageProvider.Write(filePath, content);
    }

    public void Delete(string filePath)
    {
        _fileSystemStorageProvider.Delete(filePath);
    }

    public string GetSignature(string filePath)
    {
        return _fileSystemStorageProvider.GetSignature(filePath);
    }
}
