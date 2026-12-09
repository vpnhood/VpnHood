using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Quic.MsQuic;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Net.VpnAdapters.WindowsVpnPlugin;
using Windows.ApplicationModel.AppService;
using Windows.Networking.Vpn;
using VpnHood.Core.Client.Devices.WindowsVpnPlugin;

namespace VpnHood.Core.Client.VpnServices.Host.WindowsVpnPlugin;

// The VPN service in the VPN host: the plug-in's callbacks Windows makes when the profile connects, and
// the handler of the service host it makes for each connect, as IosVpnService is both on iOS. Not
// IVpnPlugIn itself: Windows needs the C#/WinRT component's callable wrapper, which a plain library's
// class lacks - it compiles, then activation fails - so the component's bridge is what Windows calls, and
// it forwards here. One per VPN host process, which the bridge keeps.
internal sealed class WindowsVpnPluginService : IVpnServiceHandler
{
    private static readonly TimeSpan ConnectTimeout = WindowsVpnPluginDevice.PluginConnectTimeout;
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(15);
    // a connect Windows makes soon after: again within 5 s after a restart, within 2.6 s after an app's switch
    private static readonly TimeSpan SessionWaitTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ProfilesLookupTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProfileDisconnectTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan ProfileLookInterval = TimeSpan.FromMilliseconds(200);
    private readonly Lock _hostLock = new();
    private VpnServiceHost? _host;
    private volatile WindowsVpnPluginAppServiceListener? _appServiceListener;
    private volatile VpnChannel? _channel;
    private VpnChannel? _connectedChannel; // the connection Windows holds, until its Disconnect
    private volatile WindowsVpnPluginAdapter? _adapter;
    private volatile TaskCompletionSource<WindowsVpnPluginAdapter> _adapterTcs = NewAdapterTcs();
    private volatile Task _disconnectTask = Task.CompletedTask; // the session's close a Disconnect started
    private volatile Task _profileDisconnectTask = Task.CompletedTask; // the last connection's, asked at its end
    private int _terminationRequested;
    private int _connectCount; // Windows' connects so far: a connection's end and the host's release tell by it

    public void Connect(VpnChannel channel)
    {
        VhLogger.Instance.LogInformation("Windows asked the VPN plug-in to connect.");
        Interlocked.Exchange(ref _terminationRequested, 0);
        var connectCount = BeginConnect(channel);
        try {
            var host = GetHost();

            var connectTask = host.TryConnect(forceReconnect: true);
            var adapterTask = _adapterTcs.Task;
            var startedTask = WaitForChannelStart(adapterTask);

            // IVpnPlugIn.Connect is a synchronous contract: StartWithMainTransport must be called before it
            // returns, so the callback thread waits - but on completion events, never a poll.
            var stopwatch = Stopwatch.StartNew();
            var finishedIndex = Task.WaitAny([startedTask, connectTask], ConnectTimeout);
            if (finishedIndex == -1)
                throw new TimeoutException("The VPN adapter did not start in time.");

            if (finishedIndex == 1) {
                // The client session settled first. False means it could not connect; so does no adapter made, as the
                // host's connect also returns true once a session that failed before making one has ended
                if (!connectTask.Result || !adapterTask.IsCompleted)
                    throw new InvalidOperationException("The VPN could not establish its client session.");

                var remaining = ConnectTimeout - stopwatch.Elapsed;
                if (remaining < TimeSpan.Zero)
                    remaining = TimeSpan.Zero;
                if (Task.WaitAny([startedTask], remaining) == -1)
                    throw new TimeoutException("The VPN adapter did not start in time.");
            }

            // the adapter went before it started: the session ended itself, refused by the server, say
            if (startedTask.IsCanceled)
                throw new OperationCanceledException("The VPN session ended before its adapter started.");

            // an adapter's start failure surfaces here
            startedTask.VhWaitSync();

            // Under the lock EndConnection takes the connection in: a session that ended once its adapter had started
            // found none to give back, and Windows would hold the VPN connected with no adapter.
            lock (_hostLock) {
                if (_channel != channel)
                    throw new OperationCanceledException("The VPN session ended before its connection was made.");

                Volatile.Write(ref _connectedChannel, channel);
            }

            VhLogger.Instance.LogInformation("The VPN adapter and the Windows VPN channel started.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The Windows VPN plug-in could not connect.");

            // First: a connect that made no adapter has no adapter's end to end it, and the host's stop for its session
            // may have come already, whose release lets the host go only once no connection is left
            EndConnection(connectCount);

            // a session that ended itself has written why; a disconnect could write its end first, with no reason
            if (ex is not OperationCanceledException)
                TryDisconnect().VhWaitSync();

            channel.TerminateConnection(ex.Message);
        }
    }

    // Under the lock EndConnection looks at the count under, so an older connection's end leaves this connect alone.
    // Returns this connect's count
    private int BeginConnect(VpnChannel channel)
    {
        lock (_hostLock) {
            var connectCount = Interlocked.Increment(ref _connectCount);
            Volatile.Write(ref _connectedChannel, null);
            _channel = channel;
            if (_adapterTcs.Task.IsCompleted)
                _adapterTcs = NewAdapterTcs();

            _adapter = null;
            return connectCount;
        }
    }

    public void Disconnect(VpnChannel channel)
    {
        VhLogger.Instance.LogInformation("Windows asked the VPN plug-in to disconnect.");
        Volatile.Write(ref _connectedChannel, null);

        // Windows ends its connection once this returns with the channel stopped (RAS ends it 15 s on otherwise), and
        // a sleep that came while this waited for the session's close froze that end half-way: the dial at the wake
        // then hung in Windows for good. So the adapter and the channel stop now, the adapter first so no packet meets
        // a stopped channel, and the close - a bye that waits on the network - runs on under the VPN task's deferral.
        StopAdapter(_adapter);
        StopChannel(channel);

        VpnServiceHost? host;
        lock (_hostLock)
            host = _host;

        if (host is not null)
            _disconnectTask = host.TryDisconnect();
    }

    // The VPN task's run, after Windows' callback: Windows suspends this process between VPN events, so a session's
    // close that Disconnect started ends first. Bounded, so a hung close never holds the run for good.
    public async Task WaitForDisconnect()
    {
        try {
            await _disconnectTask.WaitAsync(DisconnectTimeout).Vhc();
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogWarning("The disconnect did not finish in time; returning to Windows.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The Windows VPN plug-in could not disconnect.");
        }
    }

    public void Encapsulate(VpnChannel channel, VpnPacketBufferList packets, VpnPacketBufferList encapsulatedPackets)
    {
        // An exception escaping this WinRT callback takes down the VPN host.
        try {
            // Without an adapter the buffers stay in the source list, where Windows takes them back:
            // appended to encapsulatedPackets, they would leave through the channel's UDP socket.
            _adapter?.OnEncapsulate(packets, encapsulatedPackets);
        }
        catch (Exception ex) {
            // A callback failure means packet ownership or the adapter's session is no longer trustworthy:
            // one visible channel transition, rather than Connected while every callback fails and the
            // traffic silently freezes.
            if (Interlocked.Exchange(ref _terminationRequested, 1) == 0) {
                VhLogger.Instance.LogError(ex, "Windows VPN encapsulation failed; terminating the channel.");
                try {
                    channel.TerminateConnection("VPN packet processing failed.");
                }
                catch (Exception terminateException) {
                    VhLogger.Instance.LogError(terminateException, "Could not terminate the failed Windows VPN channel.");
                }
            }
        }
    }

    // VpnHood injects the decrypted packets through the channel's receive buffers itself; the associated
    // transport carries no payload, so there is nothing to decapsulate. Only data arriving on that transport would
    // wake a host Windows froze with no app holding it: without the app, a reply waits until the device sends a packet.
    public void Decapsulate(VpnChannel channel, VpnPacketBuffer encapsulatedBuffer,
        VpnPacketBufferList decapsulatedPackets, VpnPacketBufferList controlPacketsToSend)
    {
    }

    public IVpnAdapter CreateAdapter(VpnAdapterSettings adapterSettings)
    {
        lock (_hostLock) {
            var channel = _channel ?? throw new InvalidOperationException("Windows has not supplied a VpnChannel.");

            // A Windows connect takes one adapter. A second comes from the host's connect for an earlier Connect that
            // gave up, still under way: it would take this connect's place, and its end would end this connection
            if (_adapter is not null)
                throw new InvalidOperationException("The VPN plug-in's connect has made its adapter already.");

            var connectCount = _connectCount;
            var adapter = new WindowsVpnPluginAdapter(channel, adapterSettings);

            // the session's end closes its adapter, which ends the connection it was made for
            adapter.Disposed += (_, _) => EndConnection(connectCount);
            _adapter = adapter;
            _adapterTcs.TrySetResult(adapter);
            return adapter;
        }
    }

    public VpnHoodClientFactory CreateClientFactory() => new();

    // an adapter starts only inside Windows' Connect, which hands it the channel's main transport
    public bool CanReconnect => false;

    // Windows shows the VPN's state itself.
    public void ShowNotification(ConnectionInfo connectionInfo, CancellationToken cancellationToken)
    {
    }

    public void StopNotification()
    {
    }

    // A connection to the package's app service, which Windows runs in this process - the app's control channel: served
    // by the session's host, which closes it with the session; with no session yet, it waits for one (GetWaitingListener).
    public async Task ServeAppConnection(AppServiceConnection connection, CancellationToken cancellationToken)
    {
        var appListener = _appServiceListener ?? GetWaitingListener();
        await appListener.Serve(connection, cancellationToken).Vhc();
    }

    // A VPN host the app's connection started before a connect: Windows, having lost its VPN host, connects again within
    // seconds, and the app's requests wait for that session rather than find none, as they did after a restart. The
    // listener takes the connection at once, so no request comes before it; only then is it known whether a connect comes.
    private WindowsVpnPluginAppServiceListener GetWaitingListener()
    {
        lock (_hostLock) {
            if (_appServiceListener is { } listener)
                return listener;

            listener = new WindowsVpnPluginAppServiceListener();
            _appServiceListener = listener;
            _ = ExpireWaitingListener(listener, CancellationToken.None);
            return listener;
        }
    }

    // Closes a waiting listener's connections unless a connect has come: at once when Windows holds the package's profile
    // disconnected, else in SessionWaitTimeout from the app's connection, the look at Windows' profiles within it.
    private async Task ExpireWaitingListener(WindowsVpnPluginAppServiceListener listener,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var profiles = await TryGetLiveProfiles(cancellationToken).Vhc();
        VhLogger.Instance.LogInformation(
            "The app connected before a connect. Profiles connected or connecting: {Count}", profiles?.Length);
        var remaining = SessionWaitTimeout - stopwatch.Elapsed;
        if (profiles is not { Length: 0 } && remaining > TimeSpan.Zero)
            await Task.Delay(remaining, cancellationToken).Vhc();

        lock (_hostLock) {
            if (_host is not null || _appServiceListener != listener)
                return;

            _appServiceListener = null;
        }

        VhLogger.Instance.LogInformation("No connect came for the app's connection; closing it.");
        listener.Dispose();
    }

    // The host's stop, once a session's end is written, with no other session to follow; the connection itself ends at
    // its adapter's end, or at its failed Connect just after (EndConnection). It may come after Windows has begun a new
    // connect, so it names no connection, and the release keeps a host that a connect uses
    public void StopSelf()
    {
        VpnServiceHost? host;
        int connectCount;
        lock (_hostLock) {
            host = _host;
            connectCount = _connectCount;
        }

        if (host is not null)
            _ = ReleaseHost(host, connectCount, CancellationToken.None);
    }

    // The host goes once Windows has disconnected the last connection, as the app's connection it serves keeps this
    // process awake, which Windows freezes between VPN events otherwise: the disconnect waited 7 s for the next one. It
    // goes SessionWaitTimeout after, unless a connect has come since or is under way or up. A connect meanwhile keeps
    // it, with the app's connection: the app's switch to another server, which Windows connected 2.6 s after its
    // disconnect once, found it closed and took 11.5 s.
    private async Task ReleaseHost(VpnServiceHost host, int connectCount, CancellationToken cancellationToken)
    {
        await _profileDisconnectTask.Vhc();
        await Task.Delay(SessionWaitTimeout, cancellationToken).Vhc();
        lock (_hostLock) {
            if (_host != host || IsConnectedSince(connectCount) || _channel is not null)
                return;

            _host = null;
            _appServiceListener = null;
        }

        host.Dispose();
    }

    // The plug-in is done with a connection, once, unless a newer connect has begun, which keeps its own: Connect's
    // wait ends, the channel and the adapter go, and Windows is asked to disconnect a connection it holds. It comes
    // when the session's end closes the adapter, as Windows holds the VPN up, its adapter closed, until it is asked,
    // and at a failed Connect, which may have made none. A connection Windows still holds - the session ended on the
    // app's request or the server's - ends through Windows' own disconnect, which then runs Disconnect: a channel the
    // plug-in stops by itself is a dropped connection, which Windows dials again.
    private void EndConnection(int connectCount)
    {
        VpnChannel? connectedChannel;
        lock (_hostLock) {
            if (IsConnectedSince(connectCount) || _channel is null)
                return;

            _adapterTcs.TrySetCanceled();
            _adapter = null;
            _channel = null;
            connectedChannel = Interlocked.Exchange(ref _connectedChannel, null);
        }

        // the profile's disconnect on its own time (ProfileDisconnectTimeout), as Windows' answer must not be cut
        if (connectedChannel is not null)
            _profileDisconnectTask = DisconnectProfile(connectedChannel, connectCount);
    }

    // Windows' look at the package's profiles, which a stalled one would hold the listener's expiry and the profile's
    // disconnect on: none where Windows does not answer in time, or the disconnect's own time ends, which is logged
    private static async Task<VpnPlugInProfile[]?> TryGetLiveProfiles(CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ProfilesLookupTimeout);
        try {
            return await WindowsVpnPluginDevice.TryGetLiveProfiles(timeoutCts.Token).Vhc();
        }
        catch (OperationCanceledException ex) {
            VhLogger.Instance.LogError(ex, "Windows did not list the package's VPN profiles in time.");
            return null;
        }
    }

    // Windows refusing leaves the channel to stop here: a dialed-again connection rather than one with no session, as
    // does a disconnect Windows does not finish in its time, the look at the profiles within it. A connect Windows
    // makes meanwhile, as for the app's switch of server, is a newer connection of the same profile, which this
    // disconnect must not end: once one has come, it disconnects nothing more and stops no channel. Only a profile
    // Windows holds connected is this disconnect's: one disconnecting is on its way down already, and one connecting is
    // this disconnect's own only until a connect is counted. Connect hands its connection over just before Windows
    // reports it connected, so a session that ended in that moment finds it Connecting, as it does a dial Windows has
    // not handed to the plug-in yet, the person's next connect or another app's: the profiles are looked at again until
    // one reads Connected, which a newer dial does only once its connect is counted, or none reads Connecting or a
    // status that went with its connection as it was listed, or a connect is counted.
    private async Task DisconnectProfile(VpnChannel channel, int connectCount)
    {
        using var timeoutCts = new CancellationTokenSource(ProfileDisconnectTimeout);
        try {
            VhLogger.Instance.LogInformation("Asking Windows to disconnect the VPN profile...");
            var connectedProfiles = await GetLiveProfiles(timeoutCts.Token).Vhc();
            if (connectedProfiles.Count == 0)
                throw new InvalidOperationException("Windows lists no connected VPN profile of this package.");

            while (!IsConnectedSince(connectCount) &&
                   !HasStatus(connectedProfiles, VpnManagementConnectionStatus.Connected) &&
                   connectedProfiles.Any(IsSettling)) {
                await Task.Delay(ProfileLookInterval, timeoutCts.Token).Vhc();
                connectedProfiles = await GetLiveProfiles(timeoutCts.Token).Vhc();
            }

            var agent = new VpnManagementAgent();
            var disconnectCount = 0;
            foreach (var profile in connectedProfiles) {
                if (WindowsVpnPluginDevice.TryGetConnectionStatus(profile) != VpnManagementConnectionStatus.Connected)
                    continue;

                if (IsConnectedSince(connectCount)) {
                    VhLogger.Instance.LogInformation("Windows connected again meanwhile, so the profile stays connected.");
                    return;
                }

                var status = await agent.DisconnectProfileAsync(profile).AsTask(timeoutCts.Token).Vhc();
                if (status is not (VpnManagementErrorStatus.Ok or VpnManagementErrorStatus.AlreadyDisconnecting))
                    throw new InvalidOperationException($"Windows could not disconnect the VPN profile. Status: {status}");

                disconnectCount++;
            }

            if (disconnectCount == 0) {
                VhLogger.Instance.LogInformation("Windows holds the VPN profile connected no more, so nothing is disconnected.");
                return;
            }

            VhLogger.Instance.LogInformation("Windows has disconnected the VPN profile.");
        }
        catch (Exception ex) {
            if (IsConnectedSince(connectCount)) {
                VhLogger.Instance.LogError(ex, "Windows did not disconnect the VPN profile, and has connected again.");
                return;
            }

            VhLogger.Instance.LogError(ex, "Windows did not disconnect the VPN profile, so the plug-in stops its channel.");
            StopChannel(channel);
        }
    }

    private static async Task<IReadOnlyList<VpnPlugInProfile>> GetLiveProfiles(CancellationToken cancellationToken)
    {
        return await TryGetLiveProfiles(cancellationToken).Vhc() ??
               throw new InvalidOperationException("Windows did not list the package's VPN profiles.");
    }

    private static bool HasStatus(IReadOnlyList<VpnPlugInProfile> profiles, VpnManagementConnectionStatus status)
    {
        return profiles.Any(x => WindowsVpnPluginDevice.TryGetConnectionStatus(x) == status);
    }

    // Connecting, or a status that went with its connection as the profile was listed, which the next list tells
    private static bool IsSettling(VpnPlugInProfile profile)
    {
        return WindowsVpnPluginDevice.TryGetConnectionStatus(profile) is null or VpnManagementConnectionStatus.Connecting;
    }

    private bool IsConnectedSince(int connectCount)
    {
        return Volatile.Read(ref _connectCount) != connectCount;
    }

    private static void StopChannel(VpnChannel channel)
    {
        try {
            channel.Stop();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not stop the Windows VPN channel.");
        }
    }

    // The session's close stops its adapter too, later, and finds it stopped. Windows' callback is sync, and the stop
    // its one block; the stop's awaits leave any synchronization context
    private static void StopAdapter(WindowsVpnPluginAdapter? adapter)
    {
        if (adapter == null)
            return;

        try {
            adapter.Stop().VhWaitSync();
        }
        catch (ObjectDisposedException) {
            // gone with its session already, so stopped
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not stop the VPN adapter.");
        }
    }

    private VpnServiceHost GetHost()
    {
        lock (_hostLock) {
            if (_host is not null)
                return _host;

            // withLogger: the VPN host is a process of its own, so the service host keeps its own log file
            var folder = WindowsVpnPluginFolders.VpnServiceFolder;
            // the listener an app's connection made while waiting for this session, if any
            var appServiceListener = _appServiceListener ?? new WindowsVpnPluginAppServiceListener();
            _host = new VpnServiceHost(
                configFolder: folder,
                dataFolder: folder,
                vpnServiceHandler: this,
                socketFactory: new ClientSocketFactory(new SystemSocketFactory(), new MsQuicClientFactory()),
                messageListener: appServiceListener,
                withLogger: true);

            _appServiceListener = appServiceListener;
            return _host;
        }
    }

    // The wait is required: the background task's deferral completes right after this callback returns, and
    // Windows may then suspend the host mid-teardown. Bounded, so a hung disconnect never holds Windows'
    // callback thread for good.
    private async Task TryDisconnect()
    {
        VpnServiceHost? host;
        lock (_hostLock)
            host = _host;

        if (host is null)
            return;

        try {
            await host.TryDisconnect().WaitAsync(DisconnectTimeout).Vhc();
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogWarning("The disconnect did not finish in time; returning to Windows.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The Windows VPN plug-in could not disconnect.");
        }
    }

    private static async Task WaitForChannelStart(Task<WindowsVpnPluginAdapter> adapterTask)
    {
        var adapter = await adapterTask.Vhc();
        await adapter.StartedTask.Vhc();
    }

    private static TaskCompletionSource<WindowsVpnPluginAdapter> NewAdapterTcs() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
