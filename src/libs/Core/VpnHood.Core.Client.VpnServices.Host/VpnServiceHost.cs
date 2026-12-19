using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Host.Sessions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;

namespace VpnHood.Core.Client.VpnServices.Host;

/// <summary>
/// Hosts the VPN service's side of the app: it takes the app's requests, connects with the options the app saved, and
/// reports the connection's state back.
/// </summary>
/// <remarks>
/// The state goes to the config folder as <see cref="ClientOptions.VpnStatusFileName"/> as the session's state changes,
/// and with an answer while the session is up; an answer on the session's way down writes only its end, where that
/// write failed, and one whose state takes too long carries the current state in memory. A session that ended because the
/// server moved, or the network lacks its address's IP version, is followed at once by a new connect where the platform
/// lets the service connect by itself (<see cref="IVpnServiceHandler.CanReconnect"/>), and that end is not written.
/// </remarks>
public class VpnServiceHost : IVpnTunnelHolder, IDisposable
{
    // The host runs what spans sessions: a connect's admission, the replaced client's close, the client's events, the
    // service's own reconnect, a stop and a revoke. A session's connect and its own ends, its client's and one with no
    // client, are its own steps (VpnServiceSession). Every connect begins a new session (VpnServiceContext). The parts
    // the sessions share live in Sessions, one class per job, and each checks the session under its own lock, so a
    // connect that a newer one replaced sees it and leaves the newer one alone. A check is not a reservation: a
    // platform call made after it may still meet a newer connect.

    // How long another app's take of the tunnel waits for a change of the block under way, within the 30 s the taker asks
    // for (WindowsVpnTunnelHold)
    private static readonly TimeSpan KillSwitchChangeTimeout = TimeSpan.FromSeconds(10);

    private readonly ApiController _apiController;
    private readonly IVpnServiceHandler _vpnServiceHandler;
    private readonly IClientSocketFactory _socketFactory;
    private readonly string _dataFolder;
    private readonly LogService? _logService;
    private readonly VpnServiceConnectState _connectState;
    private readonly VpnServiceTunnel _tunnel;
    private readonly VpnServiceKillSwitch _killSwitch;
    private readonly VpnServiceNotification _notification;
    private readonly ConnectionInfoUpdater _connectionInfoUpdater;
    private readonly TaskCompletionSource _predecessorsWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal VpnHoodClient? Client => _connectState.Client;

    internal VpnHoodClient RequiredClient =>
        Client ?? throw new InvalidOperationException("Client is not initialized.");

    /// <summary>
    /// Gets a value indicating whether the client forwards IPv4 TCP now: the live session's choice, which follows the
    /// server's support and a domain filter's needs; the client's setting before the session is up; and
    /// <see langword="false"/> with no client.
    /// </summary>
    public bool IsTcpForwarding {
        get {
            var client = Client;
            return client?.Session?.Status.IsTcpForwarding ?? client?.UseTcpForwarding ?? false;
        }
    }

    internal VpnServiceContext Context { get; }
    internal ClientReconfigurer Reconfigurer { get; }
    /// <summary>
    /// Gets the placeholder info before the service has made a real one (<see cref="ConnectionInfo.Default"/>).
    /// </summary>
    public static ConnectionInfo DefaultConnectionInfo => ConnectionInfo.Default;

    // for tests: set when a take of the tunnel starts waiting for an earlier take or release
    internal Task TunnelTakeWaiting => _tunnel.TakeWaiting;

    // for tests: set when a session's end starts waiting for a hold that another end is closing
    internal Task TunnelReleaseWaiting => _tunnel.ReleaseWaiting;

    // for tests: set when a failed connect's end starts waiting for earlier connects or a replaced client's close
    internal Task PredecessorsWaiting => _predecessorsWaiting.Task;

    // for tests: the answers' last update of the state, which goes on after an answer that stopped waiting for it
    internal Task AnswerUpdate => _connectionInfoUpdater.AnswerUpdate;

    /// <summary>
    /// Initializes a new instance of the <see cref="VpnServiceHost"/> class: it makes the config folder where it is
    /// missing, starts listening to the app, and reports <see cref="ClientState.Initializing"/>.
    /// </summary>
    /// <param name="configFolder">The VPN service's config folder (<c>IDevice.VpnServiceConfigFolder</c>).</param>
    /// <param name="dataFolder">
    /// The VPN service's data folder, with the person's proxies (<c>IDevice.VpnServiceDataFolder</c>).
    /// </param>
    /// <param name="vpnServiceHandler">The platform's part: the adapter, the client factory, and the notification.</param>
    /// <param name="socketFactory">The factory of the client's sockets.</param>
    /// <param name="messageListener">The channel the app's requests come over, which the host disposes.</param>
    /// <param name="withLogger">
    /// <see langword="true"/> to keep a log file of its own, for a VPN service in a process of its own; in the app's
    /// process, its lines go to the app's log. The default is <see langword="true"/>.
    /// </param>
    /// <param name="tunnelLock">
    /// The machine's one tunnel, where the platform has one (the desktops), or <see langword="null"/>.
    /// </param>
    /// <param name="killSwitch">
    /// The device's kill switch, where it has one (<c>IDevice.KillSwitch</c>), or <see langword="null"/>.
    /// </param>
    public VpnServiceHost(string configFolder,
        string dataFolder,
        IVpnServiceHandler vpnServiceHandler,
        IClientSocketFactory socketFactory,
        IMessageListener messageListener,
        bool withLogger = true,
        IVpnTunnelLock? tunnelLock = null,
        IVpnKillSwitch? killSwitch = null)
    {
        // the service may start before the app has made its folder: always-on, after an update
        Directory.CreateDirectory(configFolder);
#pragma warning disable CS0618 // Type or member is obsolete
        VpnServiceFolders.MigrateServiceFiles(dataFolder, configFolder);
#pragma warning restore CS0618 // Type or member is obsolete
        _dataFolder = dataFolder;
        Context = new VpnServiceContext(configFolder);
        _socketFactory = socketFactory;
        _vpnServiceHandler = vpnServiceHandler;
        _connectState = new VpnServiceConnectState(Context, vpnServiceHandler, VpnHoodClient_StateChanged);
        _tunnel = new VpnServiceTunnel(tunnelLock, this, Context);
        _killSwitch = new VpnServiceKillSwitch(killSwitch, _tunnel, Context);
        _notification = new VpnServiceNotification(vpnServiceHandler, Context, _connectState);
        _connectionInfoUpdater = new ConnectionInfoUpdater(Context, _connectState, _killSwitch);

        // A log file of its own where the VPN service has a process of its own (withLogger), opened at
        // each start request; in the app's process its lines go to the app's file, through the same
        // logger. The process's other sinks are its head's.
        _logService = withLogger ? new LogService(Context.LogFilePath) : null;
        VhLogger.TcpCloseEventId = GeneralEventId.Stream;

        // before the apiController, which may hand it a request at once
        Reconfigurer = new ClientReconfigurer(this);

        // start apiController; the transport (IMessageListener) owns endpoint/key concerns
        _apiController = new ApiController(this, messageListener);
        VhLogger.Instance.LogInformation("VpnServiceHost has been initiated...");

        // Write an initial ConnectionInfo so that the app side can discover the service state.
        _ = Context.TryWriteConnectionInfo(Context.BeginSession(),
            ConnectionInfoBuilder.BuildWithoutClient(ClientState.Initializing, sessionName: null, exception: null),
            CancellationToken.None);
    }

    /// <summary>Connects with the options the app saved, unless a connection is under way.</summary>
    /// <param name="forceReconnect">
    /// <see langword="true"/> to end a connection under way and connect anew; <see langword="false"/> to leave it.
    /// </param>
    /// <param name="isAlwaysOn">
    /// <see langword="true"/> if the system starts the VPN with no one asking, as Android's always-on; refused without
    /// <see cref="ClientOptions.AllowAlwaysOn"/>.
    /// </param>
    /// <returns>
    /// A task whose result is <see langword="true"/> once a connect was made and ran its course, its outcome in the
    /// state the app reads; <see langword="false"/> where none was made, as the host is disposed, or a connection is
    /// under way, one still starting too, where it is not forced, and where a failed connect's cleanup threw.
    /// </returns>
    /// <remarks>
    /// It never throws: a failure is reported to the app as the state's error, or, where it is not, logged. A connect
    /// ends a stop asked for before it, but for the host's first: the app's stop that came before it was for the start
    /// that brought the service up, so the service stops then, and the next connect connects.
    /// </remarks>
    public Task<bool> TryConnect(bool forceReconnect = false, bool isAlwaysOn = false)
    {
        return TryConnect(forceReconnect, isAlwaysOn, endedSessionId: null, knownHostAddresses: null);
    }

    // endedSessionId: set for the service's own reconnect, to the session that just ended. Such a connect keeps the
    // log, which holds why that session ended, and a stop asked for meanwhile wins over it.
    private async Task<bool> TryConnect(bool forceReconnect, bool isAlwaysOn, int? endedSessionId,
        HostNameAddresses? knownHostAddresses)
    {
        if (_connectState.IsDisposed)
            return false;

        try {
            var admission = _connectState.Admit(forceReconnect, endedSessionId);
            if (admission.Connect is not { } connect) {
                await EndRefusedConnect(admission).Vhc();
                return false;
            }

            try {
                // the old client is detached first, so its end is neither reported nor acted on; it closes beside this
                // connect, and a stop waits for that close
                if (connect.OldClient is { } oldClient) {
                    VhLogger.Instance.LogWarning("VpnService is killing the previous connection.");
                    oldClient.StateChanged -= VpnHoodClient_StateChanged;
                    _ = CloseOldClient(oldClient, connect.OldClientClosed);
                }

                // the new session's first word beside the older connect's cancel, whose callbacks may take a while, and
                // which a slow write would hold up
                var session = NewSession(connect.SessionId);
                var firstWord = session.WriteFirstWord(connect.ConnectToken);
                await connect.OldConnectCts.TryCancelAsync().Vhc();
                connect.OldConnectCts.Dispose();
                await firstWord.Vhc();

                await session.Connect(isAlwaysOn, keepLog: endedSessionId is not null, knownHostAddresses,
                    connect.PredecessorsEnded, connect.ConnectToken).Vhc();

                return true;
            }
            finally {
                connect.Ended.TrySetResult();
            }
        }
        catch (Exception ex) {
            if (!_connectState.IsDisconnectRequested)
                VhLogger.Instance.LogError(ex, "VpnServiceHost could not establish the connection.");

            return false;
        }
    }

    // A connect that did not begin. If a connection is under way, the app is told its state. If a stop came first, the
    // service stops, as no session will end it: iOS still waits to hear the end of the start it asked for
    private async Task EndRefusedConnect(ConnectAdmission admission)
    {
        if (admission.IsUnderWay) {
            VhLogger.Instance.LogWarning("VpnService connection is already in progress.");
            if (admission.ClientUnderWay is { } clientUnderWay)
                await _connectionInfoUpdater.Update(clientUnderWay, CancellationToken.None).Vhc();

            return;
        }

        if (admission.StopSessionId is { } stopSessionId)
            await NewSession(stopSessionId).EndWithoutClient(_connectState.ConnectsEnded, failure: null,
                CancellationToken.None).Vhc();
    }

    // the steps of the session numbered sessionId, which the shared parts refuse once a newer connect has begun: for
    // a connect, a client's end, and a stop that a connect found asked for
    private VpnServiceSession NewSession(int sessionId)
    {
        return new VpnServiceSession(sessionId, Context, _connectState, _tunnel, _killSwitch, _notification,
            _connectionInfoUpdater, Reconfigurer, _vpnServiceHandler, _socketFactory, _dataFolder, _logService,
            _predecessorsWaiting);
    }

    // A replaced client's close, which a stop waits for: its failure is logged
    private static async Task CloseOldClient(VpnHoodClient client, TaskCompletionSource closed)
    {
        try {
            await client.DisposeAsync().Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not close the replaced client.");
        }
        finally {
            closed.TrySetResult();
        }
    }

    private void VpnHoodClient_StateChanged(object? sender, EventArgs e)
    {
        // the session before the client check: one begun in between has detached this client already
        var sessionId = Context.SessionId;
        var client = (VpnHoodClient?)sender;
        if (client is null || Client != client)
            return; // the active client is changed, so ignore the event

        // a session that ended for a new connect: the app does not see its end, as the service connects again at once
        if (_connectState.IsReconnectEnd(client)) {
            if (client.State is ClientState.Disposed)
                _ = ReconnectAfterSessionEnd(client, sessionId);

            return;
        }

        VhLogger.Instance.LogDebug("VpnService update the connection info file. State:{State}, LastError: {LastError}",
            client.State, client.Session?.Status.Error);

        if (client.State is ClientState.Disposed) {
            _ = NewSession(sessionId).EndClientSession(client);
            return;
        }

        _ = _connectionInfoUpdater.Update(client, CancellationToken.None);

        // the state as the client has it now, not the context's: the write above may still wait for its lock
        _notification.ShowClientState(client, sessionId, CancellationToken.None);
    }

    // One reconnect per ended client, and none once a stop is asked for, which may have come since its end was taken for
    // a reconnect: the client's own end then runs here, as no other stops the service. After a server move it passes on
    // the new addresses the move's check found: a lookup now may still go through the old VPN, which Android tears down
    // a moment later
    private async Task ReconnectAfterSessionEnd(VpnHoodClient client, int sessionId)
    {
        if (_connectState.ClaimEndedClient(client) is not { } endedSessionId) {
            await NewSession(sessionId).EndClientSession(client).Vhc();
            return;
        }

        client.StateChanged -= VpnHoodClient_StateChanged;
        VhLogger.Instance.LogInformation("The session has ended for a new connect, so the VPN service connects again. " +
                                         "Reason: {Reason}", client.LastException?.Message);

        var newAddresses = (client.LastException as ServerAddressChangedException)?.NewAddresses;
        await TryConnect(forceReconnect: false, isAlwaysOn: false, endedSessionId, newAddresses).Vhc();
    }

    /// <summary>
    /// Disconnects: it ends a connect under way and the session, and reports the end to the app; the kill switch's
    /// block stays as it is, as lifting it is the app's call.
    /// </summary>
    /// <param name="exception">
    /// Why, reported to the app as the end's error, or <see langword="null"/> to keep the reason an earlier disconnect or
    /// a revoke gave, or else the error the session ended with, if any.
    /// </param>
    /// <returns>
    /// A task that completes once the session is gone, or a newer connect has taken the host, or a failure was logged,
    /// and at once for a disposed host; it never throws.
    /// </returns>
    public Task TryDisconnect(Exception? exception = null)
    {
        if (_connectState.IsDisposed)
            return Task.CompletedTask;

        if (exception is not (null or UserCanceledException))
            VhLogger.Instance.LogError(exception, "VpnServiceHost is disconnecting due to an error...");
        else
            VhLogger.Instance.LogDebug("VpnServiceHost is disconnecting...");

        // The mark is taken together with the connect it cancels and that connect's session, so a reconnect cannot slip
        // in between and this stop cannot end a newer session. The reason is kept with the mark, so a state the app
        // reads before the end already carries it
        return TryDisconnect(_connectState.MarkDisconnectRequested(exception));
    }

    /// <summary>
    /// Disconnects as <see cref="TryDisconnect(Exception)"/> does, on the person's word given outside the app, as by
    /// the button of the service's notification.
    /// </summary>
    /// <returns>The task <see cref="TryDisconnect(Exception)"/> gives.</returns>
    /// <remarks>
    /// A connect still under way ends with a <see cref="UserCanceledException"/>, as one the person cancels in the app:
    /// the app waits for it, and would take an end with no reason for a failure. A session that is up, or ending
    /// already, keeps its own.
    /// </remarks>
    public Task TryDisconnectByUser()
    {
        var isConnecting = Client?.State is not (ClientState.Connected or ClientState.Unstable or ClientState.Waiting or
            ClientState.Disconnecting or ClientState.Disposed);

        return TryDisconnect(isConnecting
            ? new UserCanceledException("The connect was canceled from outside the app.")
            : null);
    }

    private async Task TryDisconnect(RequestedDisconnect disconnect)
    {
        try {
            // The order matters. The session's kill-switch changes end before its client closes: the app may lift the
            // block at the client's end, and no change of this session may land after that. Waiting here is safe: a
            // session with a client is past its own block. The client starts closing before the cancel, so its connect
            // sees the close, and a person's own disconnect leaves no cancel error
            if (disconnect.Client is { } closingClient) {
                await _killSwitch.EndChanges(disconnect.SessionId).Vhc();
                _ = closingClient.DisposeAsync();
            }

            // a start still on its way - waiting for the tunnel, say - ends too, rather than connecting after
            await disconnect.ConnectCts.TryCancelAsync().Vhc();

            // again after the cancel: with no client, the connect's own start may have held the switch's lock until
            // now. The block itself stays: lifting it is the app's call
            await _killSwitch.EndChanges(disconnect.SessionId).Vhc();

            // every connect ends first, a replaced one too, with the tunnel and adapter its start may hold: the app
            // takes the session's end as "everything is released" and may connect again at once
            await disconnect.ConnectsEnded.Vhc();

            // a connect begun since owns the host now: it closes this session's client itself, and this stop reports
            // nothing
            var client = Client;
            if (Context.SessionId != disconnect.SessionId)
                return;

            if (client != null)
                await client.DisposeAsync().Vhc();

            // the tunnel goes back before the end is written: not where a connect has begun meanwhile, which keeps it
            if (!await _tunnel.TryRelease(disconnect.SessionId).Vhc())
                return;

            // The session's last word, unless the client's own end was written first: the first Disposed stands, and
            // the app's stop waits for it. Always reported as Disposed, as the client may still be closing. Its reason
            // is the stop's as it stands when the end is written: a revoke during the teardown is the end's, which
            // the app keeps the tunnel's handover and always on by
            await Context.TryWriteConnectionInfo(disconnect.SessionId, () => {
                var exception = _connectState.GetDisconnectException(disconnect.SessionId) ?? disconnect.Exception;
                return client != null
                    ? ConnectionInfoBuilder.Build(client, exception, ClientState.Disposed)
                    : ConnectionInfoBuilder.BuildWithoutClient(ClientState.Disposed, sessionName: null, exception);
            }, CancellationToken.None).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not disconnect the client.");
        }
    }

    // Another app took the machine's one tunnel and gets it when this returns, so the adapter goes down now, on this
    // thread, as Android does for a revoked VPN: else the next app's routes would meet ours. The session ends in its
    // own time. The hold's callback is sync, the head: it waits here until the tunnel may go, not for the disconnect
    void IVpnTunnelHolder.OnTunnelRevoked()
    {
        RevokeTunnel().VhWaitSync();
    }

    // Completes once the tunnel may go, with the disconnect it starts, which a test waits for. The order matters: the
    // stop is marked first, so the end that the adapter's loss brings carries the revoke as its reason; then the adapter
    // goes down here, before the disconnect, whose close of the client could otherwise take it down after this has
    // returned. The adapter is the last registered one, taken with the mark, so a connect begun after the mark is not
    // this revoke's to end. A change of the block under way ends first, as the tunnel is no longer this host's to block
    internal async Task<Task> RevokeTunnel()
    {
        VhLogger.Instance.LogInformation("Another VPN app asked for the tunnel, so this one lets it go.");
        _tunnel.Forget();

        var disconnect = _connectState.MarkDisconnectRequested(new VpnServiceRevokedException());
        if (disconnect.VpnAdapter is { } vpnAdapter)
            await VhInvoker.TryInvokeAsync("take the VPN adapter down for another app", LogLevel.Error,
                vpnAdapter.DisposeAsync).Vhc();

        // not canceled: the disconnect must start after it whatever comes, and the timeout bounds it
        await _killSwitch.WaitForChanges(KillSwitchChangeTimeout, CancellationToken.None).Vhc();
        return TryDisconnect(disconnect);
    }

    // the state an answer to the app carries, for the API controller
    internal Task<ConnectionInfo> UpdateConnectionInfoForAnswer(CancellationToken cancellationToken)
    {
        return _connectionInfoUpdater.UpdateForAnswer(cancellationToken);
    }

    // the kill switch, turned on or off, for the reconfigurer
    internal Task ReconfigureKillSwitch(bool useKillSwitch, CancellationToken cancellationToken)
    {
        return _killSwitch.Reconfigure(useKillSwitch, cancellationToken);
    }

    /// <summary>Ends the connection at once, without reporting it, and stops listening to the app.</summary>
    /// <remarks>
    /// A connect still under way is canceled first: the end of a client it has made may be reported before the host
    /// stops listening to that client.
    /// </remarks>
    public void Dispose()
    {
        if (!_connectState.TryMarkDisposed())
            return;

        // logged before the cancel, whose own lines then follow it
        VhLogger.Instance.LogDebug("VpnService Host is destroying...");
        _connectState.CancelLastConnect();

        // the end this close brings is not reported: the host stops listening to the client first
        var client = Client;
        if (client != null) {
            client.StateChanged -= VpnHoodClient_StateChanged;
            client.Dispose();
        }

        _tunnel.Dispose();

        _apiController.Dispose();
        VhLogger.Instance.LogDebug("VpnService has been destroyed.");
        _logService?.Dispose();
    }
}
