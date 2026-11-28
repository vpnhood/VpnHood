using System.Net;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.ApiClients;

namespace VpnHood.AppLogic.Test.Tests;

// When a session ended and why, as the kill switch and always on hear of it, without a VPN service: at once, or at
// the end the service's Disconnecting leaves to come, with the reason that end gives.
[TestClass]
public class SessionEndWatcherTest : TestAppBase
{
    private static readonly ApiError AppError = new IOException("the app's own").ToApiError();
    private static readonly ApiError NetworkError = new TimeoutException("the network's").ToApiError();
    private static readonly ApiError ServerError = new InvalidOperationException("the server's").ToApiError();
    private static readonly ApiError Revoke = new VpnServiceRevokedException().ToApiError();

    [TestMethod]
    public void An_end_with_no_disconnecting_is_told_at_once()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        // the app's first state tells the kill switch alone, and hands nothing over for a revoke in the word; a state
        // with a connection tells nobody
        watcher.StateChanged(AppConnectionState.None, lastState: null, Info(ClientState.None, Revoke), null, null);
        watcher.StateChanged(AppConnectionState.Connected, AppConnectionState.None, Info(ClientState.Connected),
            null, null);
        CollectionAssert.AreEqual(new[] { "connection ended" }, heard);

        // the app's own error comes before the service's
        heard.Clear();
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disposed, NetworkError), AppError, null);
        CollectionAssert.AreEqual(new[] { "connection ended", "session ended: IOException" }, heard);

        // but a revoke in the service's word comes before the app's own error, and hands the block over
        heard.Clear();
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disposed, Revoke), AppError, null);
        CollectionAssert.AreEqual(new[] { "tunnel taken", "session ended: VpnServiceRevokedException" }, heard);
    }

    [TestMethod]
    public void The_end_after_a_disconnecting_is_waited_for_and_its_revoke_comes_first()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        // the Disconnecting: the kill switch hears of it, always on waits for the end
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, sessionId: "1"), null, null);
        watcher.CheckPendingEnd(Info(ClientState.Disconnecting, sessionId: "1"), null);
        CollectionAssert.AreEqual(new[] { "connection ended" }, heard);

        // the end carries a revoke, over the app's own error, and the block goes to the app that took the tunnel
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), AppError);
        CollectionAssert.AreEqual(
            new[] { "connection ended", "tunnel taken", "session ended: VpnServiceRevokedException" }, heard);

        // told once: a later look tells nobody, or always on would end a newer session by it
        heard.Clear();
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), AppError);
        Assert.AreEqual(0, heard.Count);
    }

    [TestMethod]
    public void The_ends_own_reason_comes_before_the_disconnectings()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, NetworkError, sessionId: "1"), null, null);
        watcher.CheckPendingEnd(Info(ClientState.Disposed, ServerError, sessionId: "1"), null);
        CollectionAssert.AreEqual(new[] { "connection ended", "session ended: InvalidOperationException" }, heard);
    }

    [TestMethod]
    public void A_revoke_the_disconnecting_showed_hands_the_block_over_once()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, Revoke), null, null);
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke), null);
        CollectionAssert.AreEqual(new[] { "tunnel taken", "session ended: VpnServiceRevokedException" }, heard);
    }

    [TestMethod]
    public void Another_sessions_word_leaves_the_disconnectings_reason()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        // the end seen is a newer session's, with a revoke of its own
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, NetworkError, sessionId: "1"), null, null);
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "2"), null);
        CollectionAssert.AreEqual(new[] { "connection ended", "session ended: TimeoutException" }, heard);
    }

    [TestMethod]
    public void A_revoke_older_than_a_persons_connect_gives_way_to_the_apps_own_error()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        var revokeTime = DateTime.UtcNow;
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connecting,
            Info(ClientState.Disposed, Revoke, createdTime: revokeTime), AppError,
            revokeClearedTime: revokeTime.AddSeconds(1));
        CollectionAssert.AreEqual(new[] { "connection ended", "session ended: IOException" }, heard);
    }

    // a service that died in its teardown never ends: the wait is over, and the Disconnecting's reason stands
    [TestMethod]
    public async Task An_end_that_never_comes_is_told_by_the_disconnecting_after_the_wait()
    {
        var heard = new List<string>();
        var sessionEnded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnecting = Info(ClientState.Disconnecting, NetworkError, sessionId: "1");
        SessionEndWatcher? watcher = null;
        watcher = new SessionEndWatcher(
            connectionEnded: () => heard.Add("connection ended"),
            tunnelTaken: () => heard.Add("tunnel taken"),
            sessionEnded: error => sessionEnded.TrySetResult($"session ended: {error?.TypeName}"),
            lookAgain: () => watcher?.CheckPendingEnd(disconnecting, null)) {
            EndTimeout = TimeSpan.FromMilliseconds(100)
        };

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected, disconnecting, null, null);
        Assert.AreEqual("session ended: TimeoutException",
            await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        CollectionAssert.AreEqual(new[] { "connection ended" }, heard);
    }

    private static SessionEndWatcher CreateWatcher(List<string> heard)
    {
        return new SessionEndWatcher(
            connectionEnded: () => heard.Add("connection ended"),
            tunnelTaken: () => heard.Add("tunnel taken"),
            sessionEnded: error => heard.Add($"session ended: {error?.TypeName}"),
            lookAgain: () => { });
    }

    // the VPN service's word: its state, its error, and its session where one is up
    private static ConnectionInfo Info(ClientState clientState, ApiError? error = null, string? sessionId = null,
        DateTime? createdTime = null)
    {
        return new ConnectionInfo {
            ClientState = clientState,
            CreatedTime = createdTime ?? DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            Error = error,
            SessionInfo = sessionId is null ? null : CreateSessionInfo(sessionId),
            SessionStatus = null
        };
    }

    private static SessionInfo CreateSessionInfo(string sessionId)
    {
        return new SessionInfo {
            SessionId = sessionId,
            AccessInfo = null,
            CreatedTime = DateTime.UtcNow,
            IsUdpChannelSupported = true,
            IsQuicChannelSupported = false,
            IsTcpPacketIpV4Supported = true,
            IsTcpPacketIpV6Supported = true,
            IsTcpForwardingSupported = true,
            IsQuicPacketSupported = true,
            IsUdpPacketSupported = true,
            IsLocalNetworkAllowed = false,
            ServerLocationInfo = null,
            IsPremiumSession = false,
            SuppressedTo = SessionSuppressType.None,
            AdRequirement = AdRequirement.None,
            ChannelProtocols = [ChannelProtocol.Tcp],
            AccessKey = null,
            ClientCountry = null,
            DnsConfig = new DnsConfig {
                DnsSelection = DnsSelection.ServerDns,
                IsIncludedInVpn = true,
                IsUserSuppressed = false,
                DnsServers = [IPAddress.Parse("8.8.8.8")]
            },
            IsTrafficSplitByServer = false,
            IsIpV6SupportedByServer = false,
            ServerVersion = new Version(1, 0, 0),
            ClientPublicIpAddress = IPAddress.Parse("1.2.3.4")
        };
    }
}
