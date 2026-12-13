using System.Text.Json;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Test.Device;

// The VPN service's words where a test plays the service: as it writes them to its status file, and as its answers
// carry them
public static class TestVpnServiceWords
{
    // a word made now, as the service makes one, or at the time given, as an earlier service made one
    public static ConnectionInfo Create(ClientState clientState, ApiError? error = null, DateTime? createdTime = null)
    {
        return new ConnectionInfo {
            ClientState = clientState,
            CreatedTime = createdTime ?? DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = null,
            SessionStatus = null,
            Error = error
        };
    }

    // A word made now, written to the status file as the service writes it. One write at a time: the test writes the
    // service's words, and so do its answers, and a reader may take a word before its write has let the file go
    public static Task Write(string statusFilePath, ClientState clientState, ApiError? error = null,
        CancellationToken cancellationToken = default)
    {
        return Write(statusFilePath, Create(clientState, error), cancellationToken);
    }

    // the word given, written as the service writes it: replaced whole, under the writers' lock
    public static async Task Write(string statusFilePath, ConnectionInfo connectionInfo,
        CancellationToken cancellationToken)
    {
        using var writeLock = await AsyncLock.LockAsync(statusFilePath, cancellationToken);
        var configFolder = Path.GetDirectoryName(statusFilePath) ??
                           throw new ArgumentException("The status file is in no folder.", nameof(statusFilePath));

        using var statusLock = await VpnServiceStatusFile.LockAsync(configFolder, cancellationToken);
        await FileUtils.WriteAllTextAtomicAsync(statusFilePath, JsonSerializer.Serialize(connectionInfo),
            cancellationToken);
    }

    // The status file's word once no write is under way, read as the manager reads it, which lets the service write
    // meanwhile
    public static async Task<ConnectionInfo> Read(string statusFilePath, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        while (true) {
            if (TryRead(statusFilePath) is { } connectionInfo)
                return connectionInfo;

            await Task.Delay(TimeSpan.FromMilliseconds(20), timeoutCts.Token);
        }
    }

    // an answer with the word given, and the request's error where it failed
    public static Memory<byte> Answer(ConnectionInfo connectionInfo, ApiError? apiError = null)
    {
        return JsonSerializer.SerializeToUtf8Bytes(new ApiResponse<object> {
            ConnectionInfo = connectionInfo,
            ApiError = apiError,
            Result = null
        });
    }

    // The service's side of each request: the answer carries the status file's word, and a disconnect ends the service,
    // its end written to the file once the answer has the word before, as an answer may carry the live state
    public static async Task<Memory<byte>> Play(string statusFilePath, string requestType,
        CancellationToken cancellationToken)
    {
        var connectionInfo = await Read(statusFilePath, cancellationToken);
        if (requestType == nameof(ApiDisconnectRequest))
            await Write(statusFilePath, ClientState.Disposed, cancellationToken: cancellationToken);

        return Answer(connectionInfo);
    }

    private static ConnectionInfo? TryRead(string statusFilePath)
    {
        try {
            using var stream = new FileStream(statusFilePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            return JsonSerializer.Deserialize<ConnectionInfo>(stream);
        }
        catch (Exception ex) when (ex is IOException or JsonException) {
            return null;
        }
    }
}
