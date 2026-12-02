using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client;

// The server of the session that is up, on disk until the client closes. A VPN host's crash closes nothing: Windows
// holds its connection, whose routes still send everything but this server into the dead tunnel, so the redial can
// reach this server only (ServerFinder tries it first).
// A client's close deletes its own record, not one a newer client of the process wrote since, as a forced reconnect
// closes the old client in the background, often after the new one has written its record; with it go the records no
// client of the process wrote, as a crash leaves under any key. A client writes nothing after its close.
internal class ConnectedServerFile(string folderPath, string tokenId)
{
    // the process's clients' writes and closes, one at a time, and the client that last wrote each record, by its path,
    // whose case Windows and macOS do not tell apart: two clients may name one folder in two ways. A write holds the
    // lock across its file's write, so it is a semaphore, never disposed: it has no wait handle to free
    private static readonly SemaphoreSlim FolderLock = new(1, 1);
    private static readonly Dictionary<string, ConnectedServerFile> Writers = new(
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal);

    // named by the key's ID, which anyone can write
    private readonly string _filePath =
        Path.GetFullPath(Path.Combine(folderPath, FileUtils.ReplaceInvalidFileNameChars(tokenId) + ".json"));

    private volatile bool _isClosed;

    // a close's wait, for a write under way at most: no caller's cancel stops a close, this ends only one that would hang
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);

    // a file an update left mid-session may not parse: that is no server to try, not a failed connect
    public Task<VpnEndPoint?> Read(CancellationToken cancellationToken)
    {
        return JsonUtils.TryDeserializeFileAsync<VpnEndPoint>(_filePath, cancellationToken);
    }

    // nothing once the client's close has begun (Retire): a write after it would be the record's last, which the close then
    // deletes, a newer client's own write gone with it
    public async Task Write(VpnEndPoint vpnEndPoint, CancellationToken cancellationToken)
    {
        await FolderLock.WaitAsync(cancellationToken).Vhc();
        try {
            if (_isClosed)
                return;

            Directory.CreateDirectory(folderPath);
            await FileUtils.WriteAllTextAtomicAsync(_filePath, JsonSerializer.Serialize(vpnEndPoint), cancellationToken)
                .Vhc();

            Writers[_filePath] = this;
        }
        finally {
            FolderLock.Release();
        }
    }

    // At the client's close's start, which a graceful close's teardown may keep from its end for a while
    // no wait: a write under way finishes, and the close, which takes the lock, removes what it wrote
    public void Retire()
    {
        _isClosed = true;
    }

    // In the client's close, which must run to its end: the graceful close awaits it, the quick close starts it.
    public async Task Close()
    {
        using var timeoutCts = new CancellationTokenSource(CloseTimeout);
        await FolderLock.WaitAsync(timeoutCts.Token).Vhc();
        try {
            _isClosed = true;
            try {
                if (!Directory.Exists(folderPath))
                    return;

                foreach (var filePath in Directory.EnumerateFiles(folderPath).Select(Path.GetFullPath).ToArray()) {
                    if (Writers.TryGetValue(filePath, out var writer) && writer != this)
                        continue;

                    File.Delete(filePath);
                    Writers.Remove(filePath);
                }

                // nothing left behind where no newer client's record is
                if (!Directory.EnumerateFileSystemEntries(folderPath).Any())
                    Directory.Delete(folderPath);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not delete the connected servers' records.");
            }
        }
        finally {
            FolderLock.Release();
        }
    }
}
