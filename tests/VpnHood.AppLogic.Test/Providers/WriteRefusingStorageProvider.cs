using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Providers;

// files on disk that can be read but, while it refuses, not written, as on a full disk: each write fails and leaves the
// file as it was
internal sealed class WriteRefusingStorageProvider : IStorageProvider
{
    private readonly FileSystemStorageProvider _fileSystem = new();

    public bool IsRefusing { get; set; } = true;

    public string? Read(string filePath) => _fileSystem.Read(filePath);

    public void Write(string filePath, string content)
    {
        if (IsRefusing)
            throw new IOException("Test: there is not enough space on the disk.");

        _fileSystem.Write(filePath, content);
    }

    public void Delete(string filePath) => _fileSystem.Delete(filePath);

    public string GetSignature(string filePath) => _fileSystem.GetSignature(filePath);
}
