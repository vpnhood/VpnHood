using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Client.VpnServices.Manager;

// What the manager knows of the VPN service's state: the status file the service rewrites at each state change, and the
// last word read, answered or made. The app sees each word but a private one, which the manager keeps for itself, and
// hears of a change of what it acts on, raised on the thread pool once the word shows, outside the lock
internal sealed class VpnServiceStateStore
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private readonly Lock _lock = new();
    private readonly string _filePath;
    private ConnectionInfo _connectionInfo;
    private ConnectionInfo _publishedConnectionInfo;
    private bool _isPublished; // the app knows no state before its first word, which is a change whatever it says

    public event EventHandler? StateChanged;

    public VpnServiceStateStore(string configFolder)
    {
        _filePath = Path.Combine(configFolder, ClientOptions.VpnStatusFileName);
        _connectionInfo = TryReadAtStart() ?? Build(ClientState.None);
        _publishedConnectionInfo = _connectionInfo;
    }

    // the last word, a private one too: what the manager acts on
    public ConnectionInfo ConnectionInfo {
        get {
            lock (_lock)
                return _connectionInfo;
        }
    }

    // the last word the app may see
    public ConnectionInfo PublishedConnectionInfo {
        get {
            lock (_lock)
                return _publishedConnectionInfo;
        }
    }

    // A look at the status file: the service's word, or null where it had none, which keeps the word held. The app hears
    // of its first look either way
    public void AcceptFile(ConnectionInfo? connectionInfo)
    {
        Accept(connectionInfo, isPrivate: false);
    }

    // A look's word from the status file, as AcceptFile, but a live one free of error and older than the word shown
    // goes in unseen: the service writes its file after it makes its word, so an answer may have told a newer one, and
    // the look's own status request shows the state. Not skipped: after a step back of the service's clock, the answers
    // pass their freshness rule only against it
    public void AcceptFileBeforeAnswer(ConnectionInfo? connectionInfo)
    {
        ConnectionInfo? changedFrom;
        ConnectionInfo publishedConnectionInfo;
        lock (_lock) {
            var isPrivate = connectionInfo is { Error: null } && connectionInfo.IsStarted() &&
                            connectionInfo.CreatedTime < _publishedConnectionInfo.CreatedTime;

            changedFrom = AcceptUnderLock(connectionInfo, isPrivate);
            publishedConnectionInfo = _publishedConnectionInfo;
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, publishedConnectionInfo);
    }

    // a service's word the manager keeps from the app, which goes on seeing the word before it
    public void AcceptPrivate(ConnectionInfo connectionInfo)
    {
        Accept(connectionInfo, isPrivate: true);
    }

    // the word held shows, a private one too, which the manager keeps for itself no longer
    public void PublishHeld()
    {
        ConnectionInfo? changedFrom;
        ConnectionInfo connectionInfo;
        lock (_lock) {
            connectionInfo = _connectionInfo;
            changedFrom = AcceptUnderLock(connectionInfo, isPrivate: false);
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, connectionInfo);
    }

    // An answer's word, where it is no older than the one held: the manager's own, as a start's Initializing, has no time,
    // so an answer never replaces it, as during a start it may be an older service's; the status file does
    public bool TryAcceptReply(ConnectionInfo connectionInfo, bool isPrivate)
    {
        ConnectionInfo? changedFrom;
        lock (_lock) {
            if (!(connectionInfo.CreatedTime >= _connectionInfo.CreatedTime))
                return false;

            changedFrom = AcceptUnderLock(connectionInfo, isPrivate);
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, connectionInfo);

        return true;
    }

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
    // takes for "not yet". The app hears of it once written, so a look its handler makes reads the file with it
    public async Task<ConnectionInfo> Set(ClientState clientState, Exception? ex)
    {
        var connectionInfo = Build(clientState, ex: ex);
        ConnectionInfo? changedFrom;
        lock (_lock)
            changedFrom = AcceptUnderLock(connectionInfo, isPrivate: false);

        try {
            using var timeoutCts = new CancellationTokenSource(WriteTimeout);
            await File.WriteAllTextAsync(_filePath, JsonSerializer.Serialize(connectionInfo), timeoutCts.Token).Vhc();
        }
        catch {
            // it is ok if we can't write to the file
            // It means the service is overwriting the file
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, connectionInfo);

        return connectionInfo;
    }

    private void Accept(ConnectionInfo? connectionInfo, bool isPrivate)
    {
        ConnectionInfo? changedFrom;
        ConnectionInfo publishedConnectionInfo;
        lock (_lock) {
            changedFrom = AcceptUnderLock(connectionInfo, isPrivate);
            publishedConnectionInfo = _publishedConnectionInfo;
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, publishedConnectionInfo);
    }

    // The word held, or the one held kept for null, and shown unless private. The word shown before it, where the app is
    // to hear of the change; else null
    private ConnectionInfo? AcceptUnderLock(ConnectionInfo? connectionInfo, bool isPrivate)
    {
        if (connectionInfo != null)
            _connectionInfo = connectionInfo;

        if (isPrivate)
            return null;

        var lastPublished = _publishedConnectionInfo;
        _publishedConnectionInfo = connectionInfo ?? lastPublished;
        if (_isPublished && !IsChange(lastPublished, _publishedConnectionInfo))
            return null;

        _isPublished = true;
        return lastPublished;
    }

    // what the app acts on: the state, the adapter's start, and the ad's route, as an ad that moved to its next route
    // keeps the state, and the app shows it again from that route's networks
    private static bool IsChange(ConnectionInfo lastPublished, ConnectionInfo connectionInfo)
    {
        return lastPublished.ClientState != connectionInfo.ClientState ||
               lastPublished.SessionStatus?.IsAdapterStarted != connectionInfo.SessionStatus?.IsAdapterStarted ||
               lastPublished.SessionStatus?.AdRoute != connectionInfo.SessionStatus?.AdRoute;
    }

    private void RaiseStateChanged(ConnectionInfo lastPublished, ConnectionInfo connectionInfo)
    {
        VhLogger.Instance.LogDebug("The VpnService state has been changed. {OldState} => {NewState}",
            lastPublished.ClientState, connectionInfo.ClientState);

        Task.Run(() => StateChanged?.Invoke(this, EventArgs.Empty), CancellationToken.None);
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
