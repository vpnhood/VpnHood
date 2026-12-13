using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// What the manager knows of the VPN service's state: the status file the service rewrites at each state change, and the
// last word read, answered or made. The app sees each word but a private one, which the manager keeps for itself, and
// hears of a change of what it acts on, raised on the thread pool once the word shows, outside the lock
internal sealed class VpnServiceStateStore
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private readonly Lock _lock = new();
    private readonly string _configFolder;
    private readonly string _filePath;
    private ConnectionInfo _connectionInfo;
    private ConnectionInfo _publishedConnectionInfo;
    private bool _isPublished; // the app knows no state before its first word, which is a change whatever it says

    public event EventHandler? StateChanged;

    public VpnServiceStateStore(string configFolder)
    {
        _configFolder = configFolder;
        _filePath = Path.Combine(configFolder, ClientOptions.VpnStatusFileName);
        _connectionInfo = ReadAtStart();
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
    // so an answer never replaces it, as during a start it may be an older service's; the status file does. The word
    // held for a status the start could not read gives way to any answer, which knows the state it does not
    public bool TryAcceptReply(ConnectionInfo connectionInfo, bool isPrivate)
    {
        ConnectionInfo? changedFrom;
        lock (_lock) {
            if (!(connectionInfo.CreatedTime >= _connectionInfo.CreatedTime) && !IsUnreadStatus(_connectionInfo))
                return false;

            changedFrom = AcceptUnderLock(connectionInfo, isPrivate);
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, connectionInfo);

        return true;
    }

    // The VPN service replaces the status file whole at each state change. The read lets writers in: a reader that
    // kept them out would fail the service's write and lose that state, and a stop would wait out its timeout for a
    // Disposed that never came. A read that finds no file, or cannot read it a moment, is null: the next one gets it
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

    // The app's own state at its start, which the app reads sync (rule 17), as TryRead does. No file is no service; one
    // it cannot read holds a state not known, kept as a teardown, which the next stop resolves: taken for none, a
    // revoke that teardown's end carries would be missed
    private ConnectionInfo ReadAtStart()
    {
        try {
            using var stream = OpenToRead();
            return JsonSerializer.Deserialize<ConnectionInfo>(stream) ??
                   throw new JsonException("The status file holds no word.");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            return Build(ClientState.None);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex,
                "Could not read the VPN service's status; its state is resolved as a teardown's. FilePath: {FilePath}",
                _filePath);

            return Build(ClientState.Disconnecting);
        }
    }

    // Whether the word held is the one for a status the start could not read, which only the service's answer or a
    // later read can tell
    public bool IsStatusUnread {
        get {
            lock (_lock)
                return IsUnreadStatus(_connectionInfo);
        }
    }

    // the word ReadAtStart holds for a status it could not read: the store makes no other Disconnecting
    private static bool IsUnreadStatus(ConnectionInfo connectionInfo)
    {
        return connectionInfo is { ClientState: ClientState.Disconnecting, CreatedTime: null };
    }

    private FileStream OpenToRead()
    {
        return new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    // A start's Initializing, which must be in the file before the device is asked for the service: the word left
    // there, an ended service's Disposed say, would read as the new service's first. Written under the writers' lock by
    // a deadline of its own, and taken once written. Throws where it could not be written, the state held as it was
    public async Task SetInitializing()
    {
        var connectionInfo = Build(ClientState.Initializing);
        using var timeoutCts = new CancellationTokenSource(WriteTimeout);
        try {
            using var statusLock = await VpnServiceStatusFile.LockAsync(_configFolder, timeoutCts.Token).Vhc();
            await WriteUnderLock(connectionInfo, timeoutCts.Token).Vhc();
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested) {
            throw new TimeoutException(
                $"Could not write the VPN service's status in {WriteTimeout.TotalSeconds} seconds.", ex);
        }

        Accept(connectionInfo, isPrivate: false);
    }

    // A failed start's end, Disposed with its error, only where the file still holds the start's own Initializing:
    // looked at and written under the writers' lock, so the service's first word, which may come at any moment, is
    // never put out by it. False where the file holds another word or could not be looked at, which leaves it and the
    // state held as they are
    public async Task<bool> TryEndInitializing(Exception error)
    {
        try {
            using var timeoutCts = new CancellationTokenSource(WriteTimeout);
            using var statusLock = await VpnServiceStatusFile.LockAsync(_configFolder, timeoutCts.Token).Vhc();
            if (await ReadUnderLock(timeoutCts.Token).Vhc() is not
                { ClientState: ClientState.Initializing, CreatedTime: null })
                return false;

            await TakeAndWrite(Build(ClientState.Disposed, error), timeoutCts.Token).Vhc();
            return true;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not look at the VPN service's status at the start's end.");
            return false;
        }
    }

    // The end of a service whose channel is gone, looked at and written under the writers' lock: the service's own word
    // that ends it stays, a revoke's say; else the end given goes in, over no file, a text that is no word, or another
    // word the service left as it died. False where the file could not be read, as where another process holds it: an
    // end in it would be lost, so it and the state held stay as they are
    public async Task<bool> TryResolveLostChannel(ClientState endState, Exception? ex)
    {
        try {
            using var timeoutCts = new CancellationTokenSource(WriteTimeout);
            using var statusLock = await VpnServiceStatusFile.LockAsync(_configFolder, timeoutCts.Token).Vhc();
            var fileInfo = await ReadUnderLock(timeoutCts.Token).Vhc();
            if (fileInfo is { CreatedTime: not null, ClientState: ClientState.None or ClientState.Disposed }) {
                Accept(fileInfo, isPrivate: false);
                return true;
            }

            await TakeAndWrite(Build(endState, ex), timeoutCts.Token).Vhc();
            return true;
        }
        catch (Exception readException) {
            VhLogger.Instance.LogDebug(readException,
                "Could not read the VPN service's status, so the end of a service whose channel is gone is unknown.");

            return false;
        }
    }

    // The file's word, looked at under the writers' lock; null where there is no file, or its text is no word, as an
    // older writer's cut write, which holds no end. Throws where it cannot be read, as where another process holds it
    private async Task<ConnectionInfo?> ReadUnderLock(CancellationToken cancellationToken)
    {
        try {
            await using var stream = OpenToRead();
            return await JsonSerializer.DeserializeAsync<ConnectionInfo>(stream, cancellationToken: cancellationToken)
                .Vhc();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) {
            return null;
        }
    }

    // Under the writers' lock: the word taken, then written, replaced whole through a file beside it, as the service
    // writes it, so a reader never meets a word half-written. A failed write leaves the file as it was, to the
    // service's next word, and the word taken all the same. The app hears of it once written, so a look its handler
    // makes reads the file with it
    private async Task TakeAndWrite(ConnectionInfo connectionInfo, CancellationToken cancellationToken)
    {
        ConnectionInfo? changedFrom;
        lock (_lock)
            changedFrom = AcceptUnderLock(connectionInfo, isPrivate: false);

        try {
            await WriteUnderLock(connectionInfo, cancellationToken).Vhc();
        }
        catch (Exception writeException) {
            VhLogger.Instance.LogDebug(writeException,
                "Could not write the VPN service's status; the service's next word replaces it.");
        }

        if (changedFrom != null)
            RaiseStateChanged(changedFrom, connectionInfo);
    }

    private Task WriteUnderLock(ConnectionInfo connectionInfo, CancellationToken cancellationToken)
    {
        return FileUtils.WriteAllTextAtomicAsync(_filePath, JsonSerializer.Serialize(connectionInfo),
            cancellationToken);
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

    // What the app acts on: the state, the adapter's start, and the ad's route, as an ad that moved to its next route
    // keeps the state, and the app shows it again from that route's networks. A waiting session's identity too: a
    // session the service made in another's place, waiting on the same route, waits for an ad of its own
    private static bool IsChange(ConnectionInfo lastPublished, ConnectionInfo connectionInfo)
    {
        return lastPublished.ClientState != connectionInfo.ClientState ||
               lastPublished.SessionStatus?.IsAdapterStarted != connectionInfo.SessionStatus?.IsAdapterStarted ||
               lastPublished.SessionStatus?.AdRoute != connectionInfo.SessionStatus?.AdRoute ||
               connectionInfo.ClientState is ClientState.WaitingForAd &&
               !IsSameSession(lastPublished.SessionInfo, connectionInfo.SessionInfo);
    }

    // by both the service's own ID and the server's, as the server's alone may repeat
    private static bool IsSameSession(SessionInfo? sessionInfo, SessionInfo? other)
    {
        return sessionInfo?.LocalSessionId == other?.LocalSessionId && sessionInfo?.SessionId == other?.SessionId;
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
