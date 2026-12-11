using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Tunneling;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;

namespace VpnHood.Core.Client.VpnServices.Host.Sessions;

// One session's steps: its connect, with the client it makes, and its own ends, its client's and one with no client; a
// stop's end is the host's (TryDisconnect). The host makes one for each connect, and one where it ends a session
// itself: at its client's end, or for a stop that a connect found asked for. A session's state lives in the parts all
// sessions share, the tunnel's hold, the kill switch's block, the notification and the status file, which take its
// number and refuse it once a newer connect has begun. This class keeps none of its own, so two made for one session
// act the same.
internal sealed class VpnServiceSession(
    int sessionId,
    VpnServiceContext context,
    VpnServiceConnectState connectState,
    VpnServiceTunnel tunnel,
    VpnServiceKillSwitch killSwitch,
    VpnServiceNotification notification,
    ConnectionInfoUpdater connectionInfoUpdater,
    ClientReconfigurer reconfigurer,
    IVpnServiceHandler vpnServiceHandler,
    IClientSocketFactory socketFactory,
    string dataFolder,
    LogService? logService,
    // for tests: set when a failed connect's end starts waiting for earlier connects (PredecessorsWaiting)
    TaskCompletionSource predecessorsWaiting)
{
    // it may be a red flag for Android if the service is not stopped a while after its notification
    private static readonly TimeSpan KillServiceTimeout = TimeSpan.FromSeconds(3);

    // a newer connect has begun: the tunnel, the service and the host's client are its now
    private bool IsTakenOver => context.SessionId != sessionId;

    // The session's first word, at once: until then the status file may still hold the last session's state, its end
    // say, which the app would take for this one's (at a system's start the app wrote nothing over it)
    public Task WriteFirstWord(CancellationToken cancellationToken)
    {
        return context.TryWriteConnectionInfo(sessionId,
            ConnectionInfoBuilder.BuildWithoutClient(ClientState.Initializing, sessionName: null, exception: null),
            cancellationToken);
    }

    // keepLog: the log continues instead of starting anew. predecessorsEnded: completes when every earlier connect and
    // the replaced client have ended; a failure of this connect waits for it before it ends the session
    public async Task Connect(bool isAlwaysOn, bool keepLog, HostNameAddresses? knownHostAddresses,
        Task predecessorsEnded, CancellationToken cancellationToken)
    {
        // this connect's own client: a newer connect may replace the host's client meanwhile
        var client = await TryCreateClient(isAlwaysOn, keepLog, knownHostAddresses, predecessorsEnded,
            cancellationToken).Vhc();

        if (client is null)
            return;

        try {
            await connectionInfoUpdater.Update(client, cancellationToken).Vhc();
            notification.ShowClientState(client, sessionId, cancellationToken);

            // a reconfigure that came before the client was made, before its connect, which may wait for an ad long
            await reconfigurer.ApplyMissed(client, cancellationToken).Vhc();
            await client.Connect(cancellationToken).Vhc();
        }
        catch (Exception ex) when (IsTakenOver) {
            // a newer connect took over: the tunnel, the service and the host's client are its now, and this one closes
            // only its own client
            VhLogger.Instance.LogDebug(ex, "A connect that a newer one took over has ended.");
            _ = client.DisposeAsync();
        }
        catch (Exception ex) {
            // the client's end (EndClientSession) stops the notification and the service; a start that a requested
            // disconnect ended is no failure
            if (!connectState.IsDisconnectRequested)
                VhLogger.Instance.LogError(ex, "VpnServiceHost could not establish the connection.");

            _ = client.DisposeAsync();
        }
    }

    // A connect's steps up to its published client. Returns null if it failed or a newer connect took over; a failure
    // ends the session here, as there is no client to end it
    private async Task<VpnHoodClient?> TryCreateClient(bool isAlwaysOn, bool keepLog,
        HostNameAddresses? knownHostAddresses, Task predecessorsEnded, CancellationToken cancellationToken)
    {
        try {
            // Before the options are read. A kept reconfigure is dropped, but for its proxies' reset: the options file
            // already holds the rest, as the app writes the file before it sends one. A kill switch asked for from
            // BeginStart on is kept for Start
            await reconfigurer.Reset(cancellationToken).Vhc();
            await killSwitch.BeginStart(sessionId, cancellationToken).Vhc();

            var serviceOptions = await context.ServiceOptionsFile.Read(cancellationToken).Vhc();
            var clientOptions = serviceOptions.ClientOptions;
            logService?.Start(clientOptions.LogServiceOptions, deleteOldReport: !keepLog);
            VpnServiceContract.Verify(serviceOptions.ContractVersion);

            // check if auto start is allowed: the system's (Android's), or the app's own (a desktop's)
            if ((isAlwaysOn || clientOptions.IsAlwaysOn) && !clientOptions.AllowAlwaysOn)
                throw new AlwaysOnNotAllowedException("Auto start is only available for premium accounts.");

            VhLogger.Instance.LogInformation("VpnService is connecting... ProcessId: {ProcessId}",
                Process.GetCurrentProcess().Id);

            // create a connection info for notification
            await context.TryWriteConnectionInfo(sessionId,
                ConnectionInfoBuilder.BuildWithoutClient(ClientState.Initializing, clientOptions.SessionName,
                    exception: null),
                cancellationToken).Vhc();

            // show notification as soon as possible
            notification.ShowSessionState(sessionId, cancellationToken);

            // sni is sensitive, must be explicitly enabled
            clientOptions.ForceLogSni |=
                clientOptions.LogServiceOptions.LogEventNames.Contains(nameof(GeneralEventId.Sni),
                    StringComparer.OrdinalIgnoreCase);

            VhLogger.Instance.LogDebug("VpnService is creating a new VpnHoodClient.");
            var adapterSetting = new VpnAdapterSettings {
                AdapterName = clientOptions.AdapterName,
                AppId = clientOptions.AppId,
                Blocking = false
            };

            // the machine's one tunnel, before the adapter comes up; a null-capture starts no platform adapter, so it
            // takes none
            if (!clientOptions.UseNullCapture)
                await tunnel.EnsureTaken(sessionId, cancellationToken).Vhc();

            // The block goes up before the adapter and the connect's first packet. The client is told the switch in
            // use: under a block the system's resolver is cut off, and how the client looks names up and gets the
            // proxies' list depends on it
            clientOptions.UseKillSwitch = await killSwitch.Start(sessionId, clientOptions, cancellationToken).Vhc();

            // null-capture is host debug plumbing, so the adapter is resolved here and handed to the
            // handler ready-made
            var vpnAdapter = clientOptions.UseNullCapture
                ? new NullVpnAdapter(blocking: false)
                : vpnServiceHandler.CreateAdapter(adapterSetting);

            var client = await CreateClient(vpnAdapter, serviceOptions, knownHostAddresses, cancellationToken).Vhc();

            // not published: a newer connect began or a stop came while the client was made. It is closed, its adapter
            // not up yet, and the connect ends as canceled
            if (!connectState.TryPublishClient(client, sessionId, cancellationToken)) {
                await client.DisposeAsync().Vhc();
                throw new OperationCanceledException("The connect was canceled as its client was made.");
            }

            return client;
        }
        catch (Exception ex) when (IsTakenOver) {
            // a newer connect took over: the tunnel and the service are its now
            VhLogger.Instance.LogDebug(ex, "A connect that a newer one took over has ended.");
            return null;
        }
        catch (Exception ex) {
            // no client, so no adapter of this connect is up; earlier connects and the replaced client may still hold
            // theirs, so the end waits for them
            if (!predecessorsEnded.IsCompleted)
                predecessorsWaiting.TrySetResult();

            await EndWithoutClient(predecessorsEnded, ex, cancellationToken).Vhc();
            return null;
        }
    }

    // The client owns the adapter once it is made; until then a failure closes the adapter here and is rethrown. Live
    // filter updates need no wiring here: the filters re-read their folder manifests on Reconfigure
    private async Task<VpnHoodClient> CreateClient(IVpnAdapter vpnAdapter, VpnServiceOptions serviceOptions,
        HostNameAddresses? knownHostAddresses, CancellationToken cancellationToken)
    {
        try {
            vpnAdapter.Started += (_, adapterOptions) => VpnAdapter_Started(adapterOptions);
            connectState.SetVpnAdapter(vpnAdapter, sessionId);
            var clientFactory = vpnServiceHandler.CreateClientFactory();
            var clientParams = new VpnHoodClientParams {
                ServiceOptions = serviceOptions,
                VpnAdapter = vpnAdapter,
                SocketFactory = socketFactory,
                ConfigFolder = context.ConfigFolder,
                DataFolder = dataFolder,
                KnownHostAddresses = knownHostAddresses
            };

            return await VpnServiceClientBuilder.Build(clientFactory, clientParams, cancellationToken).Vhc();
        }
        catch {
            await VhInvoker.TryInvokeAsync("close the VPN adapter of a client not made", LogLevel.Error,
                vpnAdapter.DisposeAsync).Vhc();
            throw;
        }
    }

    // every start of the adapter, a restart too: the kill switch's block is pointed at it while its connect is current
    private void VpnAdapter_Started(VpnAdapterOptions adapterOptions)
    {
        if (IsTakenOver)
            return;

        _ = VhInvoker.TryInvokeAsync("point the kill switch's block at the tunnel", LogLevel.Error,
            () => killSwitch.Repoint(sessionId, adapterOptions, CancellationToken.None));
    }

    // A client's own end. The app takes a session's end as "everything is released" and may connect again at once, so
    // the end is written, and the service stopped, only after every earlier connect and replaced client has ended and
    // the session has let go. Until then the app is told Disconnecting
    public async Task EndClientSession(VpnHoodClient client)
    {
        try {
            if (connectState.Client != client || connectState.IsReconnectEnd(client))
                return;

            // the app may lift the block as soon as it reads Disconnecting, so the kill-switch changes end first. The
            // write skips the proxies' save and is not awaited, so neither delays the tunnel's release
            await killSwitch.EndChanges(sessionId).Vhc();
            _ = context.TryWriteConnectionInfo(sessionId,
                () => ConnectionInfoBuilder.Build(client, connectState.GetDisconnectException(sessionId),
                    ClientState.Disconnecting),
                CancellationToken.None);

            await connectState.ConnectsEnded.Vhc();
            if (connectState.Client != client || connectState.IsReconnectEnd(client) || !await TryLetGo().Vhc())
                return;

            await connectionInfoUpdater.WriteClientEnd(client, sessionId).Vhc();

            // not where a newer connect has begun meanwhile, whose notification and service they are
            if (IsTakenOver)
                return;

            // the service stops whatever the notification's close did
            VhLogger.Instance.LogDebug("VpnServiceHost requests to stop the notification and service.");
            VhInvoker.TryInvoke("stop the notification", LogLevel.Error, () => notification.Stop(sessionId));

            await Task.Delay(KillServiceTimeout).Vhc();
            StopService();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not end the client's session.");
        }
    }

    // Ends the session where it has no client: once `ends` completes and the session has let go, its end is written and
    // the service stops. Written before the stop, as a desktop's stop ends the process. failure: null if the connect
    // never began
    public async Task EndWithoutClient(Task ends, Exception? failure, CancellationToken cancellationToken)
    {
        await ends.Vhc();
        if (!await TryLetGo().Vhc())
            return;

        // A requested stop is reported with its own reason (none for a person's own), not the cancel it caused. It is
        // written here too, as the first end stands and this one may come first: the stop's own write waits for a
        // failed connect to end. Any other failure is written unless the host's dispose canceled it. The stop's
        // reason as it stands when the end is written, as a revoke that came meanwhile
        var isStopped = connectState.TryGetStopReason(sessionId, out _);
        if (isStopped || failure != null)
            await context.TryWriteConnectionInfo(sessionId,
                () => ConnectionInfoBuilder.BuildWithoutClient(ClientState.Disposed, sessionName: null,
                    connectState.TryGetStopReason(sessionId, out var stopReason) ? stopReason : failure),
                isStopped ? CancellationToken.None : cancellationToken).Vhc();

        StopService();
    }

    // Before a session's end is written: its kill-switch changes end and its tunnel goes back, as the app may lift the
    // block and take the tunnel at the end. Returns false if a newer connect had begun by then
    private async Task<bool> TryLetGo()
    {
        await killSwitch.EndChanges(sessionId).Vhc();
        return await tunnel.TryRelease(sessionId).Vhc();
    }

    // Stops the service, whatever the notification's stop did, unless a newer connect has begun, which the service now
    // serves. The platform's stop is called outside the session lock, as it may call back, so a connect can still
    // begin between the check and the stop: the two sit together, the notification's stop first, which looks at its
    // session itself
    private void StopService()
    {
        VhInvoker.TryInvoke("stop the notification", LogLevel.Error, () => notification.Stop(sessionId));
        if (!connectState.IsCurrent(sessionId))
            return;

        vpnServiceHandler.StopSelf();
    }
}
