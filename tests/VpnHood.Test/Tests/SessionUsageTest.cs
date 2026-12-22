using System.Diagnostics;
using System.Net;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;
using VpnHood.Test.Dom;
using VpnHood.Test.Extensions;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

[TestClass]
public class SessionUsageTest : TestBase
{
    [TestMethod]
    public async Task Usage_of_a_failed_request_is_dropped()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // in maintenance, the access manager never gets the request: its usage is dropped, the user has it free
        AddTraffic(session, sent: 1000, received: 2000);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() => server.SessionManager.Sync(true, TestCt));

        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;
        AddTraffic(session, sent: 3000, received: 4000);
        await server.SessionManager.Sync(true, TestCt);

        // the dropped usage, with the network's overhead
        await AssertBilled(server, token, session, unbilled: new Traffic(sent: 1120, received: 2240));
    }

    [TestMethod]
    public async Task Closes_of_an_outage_go_in_one_request()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: await TestHelper.CreateAccessToken(server));
        await using var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: await TestHelper.CreateAccessToken(server));
        var session1 = server.GetSession(client1);
        var session2 = server.GetSession(client2);

        // in an outage the first bye's sync fails, and the second bye sends nothing
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() =>
            server.SessionManager.CloseSession(session1.SessionId, TestCt));
        await server.SessionManager.CloseSession(session2.SessionId, TestCt);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;

        // back up, one status upload carries both closes
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session1));
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session2));
    }

    [TestMethod]
    public async Task Usage_of_a_lost_reply_is_billed_once()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);
        await server.SessionManager.Sync(true, TestCt);

        // applied, then its reply lost: the server drops the usage, which the access manager has billed; a gateway's
        // 504 reads as maintenance
        AddTraffic(session, sent: 1000, received: 2000);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCodeAfterApply = HttpStatusCode.GatewayTimeout;
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() => server.SessionManager.Sync(true, TestCt));

        accessManager.HttpAccessManagerServer.HttpExceptionStatusCodeAfterApply = null;
        await server.SessionManager.Sync(true, TestCt);

        await AssertBilled(server, token, session);
    }

    // a hosting company counts what the network adds too, so the server bills it, and the client shows the same
    [TestMethod]
    public async Task Usage_has_the_networks_overhead()
    {
        await using var dom = await ClientServerDom.Create(TestHelper);
        var oldUsage = dom.Client.RequiredSession.Status.TotalTraffic;
        await TestHelper.Test_TcpDownload(2_000_000);

        var serverMeter = dom.ServerSession.TrafficMeter;
        Assert.AreEqual(serverMeter.Traffic.Sent * 1.12, serverMeter.NetworkTraffic.Sent, delta: 1);

        // the download, and what its headers and other requests add
        var traffic = dom.Client.RequiredSession.Status.SessionTraffic;
        Assert.AreEqual(serverMeter.NetworkTraffic.Sent, traffic.Received, delta: 60_000);
        Assert.AreEqual(traffic, dom.Client.RequiredSession.Status.TotalTraffic - oldUsage);
    }

    [TestMethod]
    public async Task Requests_go_one_at_a_time()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // a slow access manager holds a status upload
        var statusArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accessManager.HttpAccessManagerServer.StatusArrived = () => {
            statusArrived.TrySetResult();
            return statusRelease.Task;
        };

        AddTraffic(session, sent: 1000, received: 2000);
        var statusTask = server.ConfigureAndSendStatus(TestCt).AsTask();
        await statusArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);

        // a sync waits for it, then carries what came after
        AddTraffic(session, sent: 3000, received: 4000);
        var syncTask = server.SessionManager.Sync(true, TestCt);
        Assert.IsFalse(syncTask.IsCompleted);

        accessManager.HttpAccessManagerServer.StatusArrived = null;
        statusRelease.SetResult();
        await statusTask;
        await syncTask;

        await AssertBilled(server, token, session);
    }

    // An access manager counts a server lost after a few intervals without a status: one it leaves unanswered ends
    // at the server's own timeout, long before the HTTP client's, and the next one goes
    [TestMethod]
    public async Task A_status_left_unanswered_ends_at_its_timeout_and_the_next_one_goes()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = new VpnHoodServer(accessManager, new ServerOptions {
            SocketFactory = new TestSocketFactory(),
            StoragePath = TestHelper.WorkingPath,
            AutoDisposeAccessManager = false,
            PublicIpDiscovery = false,
            StatusTimeout = TimeSpan.FromMilliseconds(500)
        });
        await server.Start(TestCt);
        Assert.AreEqual(ServerState.Ready, server.State);
        var baseAccessManager = (TestAccessManager)accessManager.HttpAccessManagerServer.BaseAccessManager;
        var lastServerStatus = baseAccessManager.LastServerStatus;

        // the access manager holds a status and never answers it
        var statusRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accessManager.HttpAccessManagerServer.StatusArrived = () => statusRelease.Task;
        await server.ConfigureAndSendStatus(TestCt).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestCt);
        Assert.AreSame(lastServerStatus, baseAccessManager.LastServerStatus);

        // the next one is answered
        accessManager.HttpAccessManagerServer.StatusArrived = null;
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreNotSame(lastServerStatus, baseAccessManager.LastServerStatus, "The status was not sent.");
        statusRelease.SetResult();
    }

    [TestMethod]
    public async Task Close_is_reported_once()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // the bye stops the session and reports its close at once
        await server.SessionManager.CloseSession(session.SessionId, TestCt);
        Assert.IsTrue(session.IsDisposed);
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session));

        // nothing more is reported for it
        Assert.IsNull(await SendStatus(server, session));
    }

    [TestMethod]
    public async Task Close_by_the_access_manager_is_not_reported_back()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // the access manager closes the session in a reply
        AddTraffic(session, sent: 1000, received: 2000);
        await ((ISessionResponseHandler)server.SessionManager).ApplySessionResponses(new Dictionary<ulong, SessionResponse> {
            [session.SessionId] = new() { ErrorCode = SessionErrorCode.SessionSuppressedBy }
        }, Stopwatch.GetTimestamp(), TestCt);
        Assert.IsTrue(session.IsDisposed);

        // its last bytes go once, without its close
        var usage = await SendStatus(server, session);
        Assert.IsNotNull(usage);
        Assert.AreEqual(SessionErrorCode.Ok, usage.ErrorCode);
        Assert.IsGreaterThanOrEqualTo(2000, usage.Sent);
        Assert.IsGreaterThanOrEqualTo(1000, usage.Received);
        Assert.IsNull(await SendStatus(server, session));
    }

    [TestMethod]
    public async Task Close_is_reported_after_a_failed_sync_and_a_stale_reply()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // a slow access manager holds a status upload made while the session was open
        var statusArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accessManager.HttpAccessManagerServer.StatusArrived = () => {
            statusArrived.TrySetResult();
            return statusRelease.Task;
        };

        AddTraffic(session, sent: 1000, received: 2000);
        var statusTask = server.ConfigureAndSendStatus(TestCt).AsTask();
        await statusArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);

        // the client's bye waits for that upload; its own sync then fails
        var closeTask = server.SessionManager.CloseSession(session.SessionId, TestCt);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        accessManager.HttpAccessManagerServer.StatusArrived = null;
        statusRelease.SetResult();
        await statusTask; // its reply still says the session is open
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() => closeTask);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;

        // the close goes with the next status upload
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session));
    }

    [TestMethod]
    public async Task Status_reply_that_crossed_an_ad_does_not_undo_it()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // a session that needs a rewarded ad has a short expiration, which the ad clears
        var clientOptions = TestHelper.CreateClientOptions(await TestHelper.CreateAccessToken(server));
        clientOptions.PlanId = ConnectPlanId.PremiumByRewardedAd;
        await using var client = await TestHelper.CreateClient(clientOptions, vpnAdapter: new TestNullVpnAdapter(),
            autoConnect: false);
        var connectTask = client.Connect(TestCt);
        await client.WaitForState(ClientState.WaitingForAd, TestCt);
        var session = server.GetSession(client);

        // the access manager builds a status reply before the ad, and the reply is held on its way back
        var statusApplied = new TaskCompletionSource<ServerCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        var statusRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accessManager.HttpAccessManagerServer.StatusApplied = serverCommand => {
            statusApplied.TrySetResult(serverCommand);
            return statusRelease.Task;
        };

        AddTraffic(session, sent: 1000, received: 2000);
        var statusTask = server.ConfigureAndSendStatus(TestCt).AsTask();
        try {
            var staleReply = await statusApplied.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);
            Assert.IsTrue(staleReply.SessionResponses.TryGetValue(session.SessionId, out var staleResponse));
            Assert.IsNotNull(staleResponse);
            Assert.IsNotNull(staleResponse.AccessUsage?.ExpirationTime);

            // the ad goes meanwhile and clears the expiration
            accessManager.HttpAccessManagerServer.StatusApplied = null;
            ((TestAccessManager)accessManager.HttpAccessManagerServer.BaseAccessManager).AddAdData("rewarded-ad");
            await client.RequiredSession.AdHandler.SendRewardedAdData("rewarded-ad", TestCt);
            Assert.IsNull(session.Response.AccessUsage?.ExpirationTime);
        }
        finally {
            statusRelease.TrySetResult(); // the held reply comes back after the ad's
        }

        // it is stale, and the ad's stays
        await statusTask;
        Assert.IsNull(session.Response.AccessUsage?.ExpirationTime);
        await connectTask;
    }

    [TestMethod]
    public async Task A_refused_extension_leaves_the_session_its_time()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // a trial session ends at a time a reward would extend
        var clientOptions = TestHelper.CreateClientOptions(await TestHelper.CreateAccessToken(server));
        clientOptions.PlanId = ConnectPlanId.PremiumByTrial;
        await using var client = await TestHelper.CreateClient(clientOptions, vpnAdapter: new TestNullVpnAdapter());
        var session = server.GetSession(client);
        var expirationTime = session.Response.AccessUsage?.ExpirationTime;
        Assert.IsNotNull(expirationTime);

        // the access manager knows nothing of the ad and refuses it: the ad's request alone hears of it
        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
            client.RequiredSession.AdHandler.SendRewardedAdData("rewarded-ad", TestCt));

        Assert.AreEqual(SessionErrorCode.RewardedAdRejected, ex.SessionResponse.ErrorCode);
        Assert.AreEqual(SessionErrorCode.Ok, session.Response.ErrorCode);

        // the access manager keeps it open too, so a sync leaves it its time, and the session still answers
        AddTraffic(session, sent: 1000, received: 2000);
        await server.SessionManager.Sync(true, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, GetAccessManagerErrorCode(accessManager, session));
        Assert.AreEqual(SessionErrorCode.Ok, session.Response.ErrorCode);
        Assert.AreEqual(expirationTime, session.Response.AccessUsage?.ExpirationTime);
        await client.UpdateSessionStatus(TestCt);
    }

    [TestMethod]
    public async Task A_refused_ad_that_the_connect_required_ends_the_session()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        // the connect waits for a rewarded ad
        var clientOptions = TestHelper.CreateClientOptions(await TestHelper.CreateAccessToken(server));
        clientOptions.PlanId = ConnectPlanId.PremiumByRewardedAd;
        await using var client = await TestHelper.CreateClient(clientOptions, vpnAdapter: new TestNullVpnAdapter(),
            autoConnect: false);

        var connectTask = client.Connect(TestCt);
        await client.WaitForState(ClientState.WaitingForAd, TestCt);
        var session = server.GetSession(client);

        // the access manager knows nothing of the ad and refuses it, which ends the session there, on the server and
        // on the client, with AdError, on which every app ends its session
        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() =>
            client.RequiredSession.AdHandler.SendRewardedAdData("rewarded-ad", TestCt));

        Assert.AreEqual(SessionErrorCode.AdError, ex.SessionResponse.ErrorCode);
        Assert.AreEqual(SessionErrorCode.AdError, session.Response.ErrorCode);
        Assert.AreEqual(SessionErrorCode.AdError, GetAccessManagerErrorCode(accessManager, session));
        var connectEx = await Assert.ThrowsExactlyAsync<SessionException>(() => connectTask);
        Assert.AreEqual(SessionErrorCode.AdError, connectEx.SessionResponse.ErrorCode);
    }

    [TestMethod]
    public async Task Close_after_a_failed_request_waits_for_the_status_upload()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // a request fails
        AddTraffic(session, sent: 1000, received: 2000);
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() => server.SessionManager.Sync(true, TestCt));
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;

        // for a minute, a bye sends nothing: an access manager that may be down gets no request from every bye
        await server.SessionManager.CloseSession(session.SessionId, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, GetAccessManagerErrorCode(accessManager, session));

        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session));
    }

    [TestMethod]
    public async Task Close_of_a_removed_session_still_goes()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // the bye's sync fails, and the session leaves memory before the next request
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await Assert.ThrowsExactlyAsync<MaintenanceException>(() =>
            server.SessionManager.CloseSession(session.SessionId, TestCt));
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;
        await server.SessionManager.RemoveSession(session, TestCt);

        // its close is not lost with it
        await server.ConfigureAndSendStatus(TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session));
    }

    [TestMethod]
    public async Task Close_made_while_a_sync_runs_goes_right_after_it()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: await TestHelper.CreateAccessToken(server));
        await using var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: await TestHelper.CreateAccessToken(server));
        var session1 = server.GetSession(client1);
        var session2 = server.GetSession(client2);

        // a slow access manager holds the sync of the first bye
        var syncArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var syncRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        accessManager.HttpAccessManagerServer.SyncArrived = () => {
            syncArrived.TrySetResult();
            return syncRelease.Task;
        };
        var closeTask1 = server.SessionManager.CloseSession(session1.SessionId, TestCt);
        await syncArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);

        // the second bye waits for it, then sends its close without waiting for a status upload
        var closeTask2 = server.SessionManager.CloseSession(session2.SessionId, TestCt);
        accessManager.HttpAccessManagerServer.SyncArrived = null;
        syncRelease.SetResult();
        await closeTask1;
        await closeTask2;

        Assert.AreEqual(SessionErrorCode.SessionClosed, GetAccessManagerErrorCode(accessManager, session2));
    }

    [TestMethod]
    public async Task Stop_reports_the_last_bytes_and_keeps_sessions_open()
    {
        using var accessManager = await CreateAccessManager();
        var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // the stop stops the sessions before its last sync, which carries all their bytes
        AddTraffic(session, sent: 1000, received: 2000);
        await server.DisposeAsync();
        await AssertTokenUsage(accessManager, token, session);

        // they stay open on the access manager, to recover after a restart
        Assert.AreEqual(SessionErrorCode.Ok, GetAccessManagerErrorCode(accessManager, session));
    }

    [TestMethod]
    public async Task Active_session_is_reported_once_per_sync_interval()
    {
        using var accessManager = await CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        var session = server.GetSession(client);

        // a short sync interval, yet longer than a loaded machine's stalls, and a cache its bytes never fill; a
        // report now
        var syncInterval = TimeSpan.FromSeconds(10);
        server.SessionManager.SessionOptions.SyncInterval = syncInterval;
        server.SessionManager.SessionOptions.SyncCacheSize = 1_000_000;
        AddTraffic(session, sent: 1, received: 1);
        await server.SessionManager.Sync(true, TestCt);

        // never idle, its bytes wait for the interval, then go, then wait again: the access manager hears of it
        AddTraffic(session, sent: 1000, received: 2000);
        Assert.IsNull(await SendStatus(server, session));
        await Task.Delay(syncInterval, TestCt);
        AddTraffic(session, sent: 3000, received: 4000);
        var usage = await SendStatus(server, session);
        Assert.IsNotNull(usage);
        Assert.IsGreaterThanOrEqualTo(6000, usage.Sent);
        Assert.IsGreaterThanOrEqualTo(4000, usage.Received);

        AddTraffic(session, sent: 1000, received: 2000);
        Assert.IsNull(await SendStatus(server, session));
    }

    // only the test sends usage: the server's own status and sync wait an hour
    private async Task<TestHttpAccessManager> CreateAccessManager()
    {
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.UpdateStatusInterval = TimeSpan.FromHours(1);
        options.SessionOptions.SyncInterval = TimeSpan.FromHours(1);
        return TestHttpAccessManager.Create(await TestHelper.CreateAccessManager(options));
    }

    private static void AddTraffic(Session session, long sent, long received)
    {
        session.TrafficMeter.OnSent(sent);
        session.TrafficMeter.OnReceived(received);
    }

    // the session's code as the access manager has it
    private static SessionErrorCode GetAccessManagerErrorCode(TestHttpAccessManager accessManager, Session session)
    {
        var fileAccessManager = (FileAccessManager)accessManager.HttpAccessManagerServer.BaseAccessManager;
        return fileAccessManager.SessionService.Sessions[session.SessionId].ErrorCode;
    }

    // a status upload, as the server's job sends one; returns what it reported for the session
    private async Task<SessionUsage?> SendStatus(VpnHoodServer server, Session session)
    {
        var accessManager = (TestHttpAccessManager)server.AccessManager;
        var baseAccessManager = (TestAccessManager)accessManager.HttpAccessManagerServer.BaseAccessManager;
        var lastServerStatus = baseAccessManager.LastServerStatus;
        await server.ConfigureAndSendStatus(TestCt);

        var serverStatus = baseAccessManager.LastServerStatus;
        Assert.IsNotNull(serverStatus);
        Assert.AreNotSame(lastServerStatus, serverStatus, "The status was not sent.");
        return serverStatus.SessionUsages.SingleOrDefault(x => x.SessionId == session.SessionId);
    }

    // stopped and its last bytes sent, the token's usage is the session's traffic, less what was dropped
    private async Task AssertBilled(VpnHoodServer server, Token token, Session session, Traffic? unbilled = null)
    {
        session.Dispose();
        await server.SessionManager.Sync(true, TestCt);
        await AssertTokenUsage((TestHttpAccessManager)server.AccessManager, token, session, unbilled);
    }

    private async Task AssertTokenUsage(TestHttpAccessManager accessManager, Token token, Session session,
        Traffic? unbilled = null)
    {
        var fileAccessManager = (FileAccessManager)accessManager.HttpAccessManagerServer.BaseAccessManager;
        var accessTokenData = await fileAccessManager.AccessTokenService.Find(token.TokenId, TestCt);
        Assert.IsNotNull(accessTokenData);

        // the session counts the client's way: what the server received, the client has sent
        var traffic = session.TrafficMeter.NetworkTraffic - (unbilled ?? new Traffic());
        Assert.AreEqual(traffic.Received, accessTokenData.Usage.Sent);
        Assert.AreEqual(traffic.Sent, accessTokenData.Usage.Received);
    }
}
