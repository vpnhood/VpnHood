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
            revokedAfterEnd: endWord => heard.Add($"revoked after end: {endWord.Error?.TypeName}"),
            lookAgain: () => watcher?.CheckPendingEnd(disconnecting, null)) {
            EndTimeout = TimeSpan.FromMilliseconds(100)
        };

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected, disconnecting, null, null);
        Assert.AreEqual("session ended: TimeoutException",
            await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
        CollectionAssert.AreEqual(new[] { "connection ended" }, heard);
    }

    // The manager's own end, as for a service it could not reach, was taken for the session's, its error for the
    // session's reason. It has no time and no session: the Disconnecting's reason stands
    [TestMethod]
    public void The_managers_own_end_is_no_sessions_end()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, NetworkError, sessionId: "1"), null, null);
        var unreachable = new VpnServiceUnreachableException("VpnService is unreachable.").ToApiError();
        watcher.CheckPendingEnd(ManagersOwn(ClientState.Disposed, unreachable), null);
        CollectionAssert.AreEqual(new[] { "connection ended", "session ended: TimeoutException" }, heard);
    }

    // A session told by its Disconnecting once the wait was over, as its teardown took long, missed the revoke its end
    // brought after: always on waited to try again, which would take the tunnel back. The revoke still stands, once
    [TestMethod]
    public async Task A_revoke_the_end_brings_after_the_wait_still_stands()
    {
        var heard = new List<string>();
        var watcher = await CreateTimedOutWatcher(heard);

        // the end comes, with a revoke: the block goes to the app that took the tunnel, and always on hears of it
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        CollectionAssert.AreEqual(new[] { "tunnel taken", "revoked after end: VpnServiceRevokedException" }, heard);

        heard.Clear();
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        Assert.AreEqual(0, heard.Count);
    }

    // after a newer session's word, or a connect, the old session's end is no longer looked for
    [TestMethod]
    public async Task A_newer_session_or_a_connect_ends_the_look_for_a_late_end()
    {
        var heard = new List<string>();
        var watcher = await CreateTimedOutWatcher(heard);
        watcher.CheckPendingEnd(Info(ClientState.Connecting, sessionId: "2"), null);
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        Assert.AreEqual(0, heard.Count);

        watcher = await CreateTimedOutWatcher(heard);
        watcher.ConnectBegun();
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        Assert.AreEqual(0, heard.Count);
    }

    // A connect begun while an older session's end was still to come left that end to be told: its revoke handed the
    // block over and stopped always on, though the connect had ended the revoke or taken the tunnel itself
    [TestMethod]
    public void A_connect_ends_the_wait_for_an_older_sessions_end()
    {
        var heard = new List<string>();
        var watcher = CreateWatcher(heard);
        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected,
            Info(ClientState.Disconnecting, NetworkError, sessionId: "1"), null, null);

        watcher.ConnectBegun();
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        CollectionAssert.AreEqual(new[] { "connection ended" }, heard);
    }

    // The manager's own word, as for a service it could not reach for a moment, ended the look for the late end, and the
    // revoke the session's end brought after was lost. It tells nothing of the session
    [TestMethod]
    public async Task The_managers_own_word_keeps_the_look_for_a_late_end()
    {
        var heard = new List<string>();
        var watcher = await CreateTimedOutWatcher(heard);
        var unreachable = new VpnServiceUnreachableException("VpnService is unreachable.").ToApiError();

        watcher.CheckPendingEnd(ManagersOwn(ClientState.Disposed, unreachable), null);
        watcher.CheckPendingEnd(Info(ClientState.Disposed, Revoke, sessionId: "1"), null);
        CollectionAssert.AreEqual(new[] { "tunnel taken", "revoked after end: VpnServiceRevokedException" }, heard);
    }

    // a watcher whose session's Disconnecting was told once the wait was over, and whose heard list is empty again
    private async Task<SessionEndWatcher> CreateTimedOutWatcher(List<string> heard)
    {
        var disconnecting = Info(ClientState.Disconnecting, NetworkError, sessionId: "1");
        var sessionEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SessionEndWatcher? watcher = null;
        watcher = new SessionEndWatcher(
            connectionEnded: () => heard.Add("connection ended"),
            tunnelTaken: () => heard.Add("tunnel taken"),
            sessionEnded: _ => sessionEnded.TrySetResult(),
            revokedAfterEnd: endWord => heard.Add($"revoked after end: {endWord.Error?.TypeName}"),
            lookAgain: () => watcher?.CheckPendingEnd(disconnecting, null)) {
            EndTimeout = TimeSpan.FromMilliseconds(100)
        };

        watcher.StateChanged(AppConnectionState.None, AppConnectionState.Connected, disconnecting, null, null);
        await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        watcher.CheckPendingEnd(disconnecting, null);
        heard.Clear();
        return watcher;
    }

    private static SessionEndWatcher CreateWatcher(List<string> heard)
    {
        return new SessionEndWatcher(
            connectionEnded: () => heard.Add("connection ended"),
            tunnelTaken: () => heard.Add("tunnel taken"),
            sessionEnded: error => heard.Add($"session ended: {error?.TypeName}"),
            revokedAfterEnd: endWord => heard.Add($"revoked after end: {endWord.Error?.TypeName}"),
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

    // the manager's own word, as for a service it could not reach: no time, no session
    private static ConnectionInfo ManagersOwn(ClientState clientState, ApiError? error)
    {
        return new ConnectionInfo {
            ClientState = clientState,
            CreatedTime = null,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            Error = error,
            SessionInfo = null,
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
