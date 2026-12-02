using System.Text.Json;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.Core.Client.VpnServices.Manager;

// What the manager knows of the VPN service's state: the status file the service rewrites at each state change,
// and the last state read, written or answered
internal sealed class VpnServiceStatus
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private readonly string _filePath;

    public VpnServiceStatus(string configFolder)
    {
        _filePath = Path.Combine(configFolder, ClientOptions.VpnStatusFileName);
        ConnectionInfo = TryReadAtStart() ?? Build(ClientState.None);
    }

    public ConnectionInfo ConnectionInfo { get; set; }

    // The VPN service rewrites the status file at each state change. The read lets writers in: a reader that kept
    // them out would fail the service's write and lose that state, and a stop would wait out its timeout for a
    // Disposed that never came. A read that finds no file, or catches it half-written, is null: the next one gets it
    public async Task<ConnectionInfo?> TryRead(CancellationToken cancellationToken)
    {
        try {
            await using var stream = OpenToRead();
            return await JsonSerializer.DeserializeAsync<ConnectionInfo>(stream, cancellationToken: cancellationToken)
                .Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch {
            return null;
        }
    }

    // The app's own state at its start, which the app reads sync (rule 17), as TryRead does
    private ConnectionInfo? TryReadAtStart()
    {
        try {
            using var stream = OpenToRead();
            return JsonSerializer.Deserialize<ConnectionInfo>(stream);
        }
        catch {
            return null;
        }
    }

    private FileStream OpenToRead()
    {
        return new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    // Written whatever its caller's cancel, by a deadline of its own: the state found, which the next read would otherwise
    // bring back as the file had it. In place, as the service writes it, not replaced whole: a replace that waits out the
    // service's write would put this older word over the service's newer one. A cut write is a part, which every reader
    // takes for "not yet"
    public async Task<ConnectionInfo> Set(ClientState clientState, Exception? ex)
    {
        ConnectionInfo = Build(clientState, ex: ex);
        try {
            using var timeoutCts = new CancellationTokenSource(WriteTimeout);
            await File.WriteAllTextAsync(_filePath, JsonSerializer.Serialize(ConnectionInfo), timeoutCts.Token).Vhc();
        }
        catch {
            // it is ok if we can't write to the file
            // It means the service is overwriting the file
        }

        return ConnectionInfo;
    }

    private static ConnectionInfo Build(ClientState clientState, Exception? ex = null)
    {
        return new ConnectionInfo {
            ProxyConnectorStatus = null,
            CreatedTime = null,
            SessionInfo = null,
            SessionStatus = null,
            ClientState = clientState,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            Error = ex?.ToApiError()
        };
    }
}
