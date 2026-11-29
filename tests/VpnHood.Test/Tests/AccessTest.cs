using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;

namespace VpnHood.Test.Tests;

[TestClass]
public class AccessTest : TestBase
{


    [TestMethod]
    public async Task Server_reject_invalid_requests()
    {
        await using var server = await TestHelper.CreateServer();

        // ************
        // *** TEST ***: request with invalid tokenId
        var token = await TestHelper.CreateAccessToken(server);
        token.TokenId = Guid.NewGuid().ToString(); //set invalid tokenId

        try {
            await using var client1 = await TestHelper.CreateClient(token);
            Assert.Fail("Client should not connect with invalid token id");
        }
        catch (Exception ex) when (ex is not AssertFailedException) {
        }

        // ************
        // *** TEST ***: request with invalid token signature
        token = await TestHelper.CreateAccessToken(server);
        token.Secret = Guid.NewGuid().ToByteArray(); //set invalid secret

        try {
            await using var client2 = await TestHelper.CreateClient(token);
            Assert.Fail("Client should not connect with invalid token secret");
        }
        catch (Exception ex) when (ex is not AssertFailedException) {
        }
    }

    [TestMethod]
    public async Task Server_reject_expired_access_hello()
    {
        await using var server = await TestHelper.CreateServer();

        // create an expired token
        var token = await TestHelper.CreateAccessToken(server, expirationTime: DateTime.Now.AddDays(-1));

        // create client and connect
        await using var client = await TestHelper.CreateClient(token, autoConnect: false);
        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() => client.Connect(TestCt));
        Assert.AreEqual(SessionErrorCode.AccessExpired, ex.SessionResponse.ErrorCode);
    }

    [TestMethod]
    public async Task Server_reject_expired_access_at_runtime()
    {
        var managerOptions = TestHelper.CreateFileAccessManagerOptions();
        managerOptions.SessionOptions.SyncInterval =
            TimeSpan.FromMinutes(10); // make sure the disconnect is not due to sync
        using var accessManager = await TestHelper.CreateAccessManager(managerOptions);
        await using var server = await TestHelper.CreateServer(accessManager);

        // the token expires once the client is connected, not a set time after it is made, which a slow connect can
        // pass; the service hands out the token it keeps, so its next usage check reads the expiry, while the server
        // keeps the one it got at the connect and does not end the session itself (SessionExpired)
        var accessToken = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(accessToken);
        var accessTokenData = await accessManager.AccessTokenService.Get(accessToken.TokenId, TestCt);
        accessTokenData.AccessToken.ExpirationTime = DateTime.UtcNow.AddSeconds(-1);

        // test expiration
        await VhTestUtil.AssertEqualsWait(ClientState.Disposed, async () => {
            await server.SessionManager.Sync(true, TestCt);
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(500));
            return client.State;
        }, cancellationToken: TestCt);

        Assert.AreEqual(SessionErrorCode.AccessExpired, client.GetSessionErrorCode());

        var sessionId = client.SessionId;
        await AssertEqualsWait(true, () => {
            var managerSession = accessManager.SessionService.Sessions.GetValueOrDefault(sessionId);
            return managerSession?.EndTime != null;
        });
    }

    [TestMethod]
    public async Task Server_ends_a_session_at_the_end_its_access_manager_reports()
    {
        // MANAGER's tower reports a free connection's end, its policy's minutes, and leaves the close to the server;
        // the test access manager does the same. The app also ends a session it was told is over, but a changed app
        // would not, so the server's own close is watched, before the app hears of the end. The end comes in the reply
        // to a usage report, which a session sends only with traffic to report
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var accessToken = await TestHelper.CreateAccessToken(server);
        await using var client = await TestHelper.CreateClient(accessToken);
        var session = server.SessionManager.GetSessionById(client.SessionId);
        Assert.IsNotNull(session);
        await TestHelper.Test_Https();
        accessManager.SessionExpirationTime = DateTime.UtcNow.AddSeconds(-1);

        await VhTestUtil.AssertEqualsWait(SessionErrorCode.SessionExpired, async () => {
            await server.SessionManager.Sync(true, TestCt);
            return session.IsDisposed ? session.Response.ErrorCode : SessionErrorCode.Ok;
        }, cancellationToken: TestCt);
    }

    [TestMethod]
    public async Task Server_reject_trafficOverflow_access()
    {
        // create server
        var managerOptions = TestHelper.CreateFileAccessManagerOptions();
        managerOptions.SessionOptions.SyncInterval = TimeSpan.FromMilliseconds(200);
        await using var server = await TestHelper.CreateServer(managerOptions);

        // create a fast expiring token
        var accessToken = await TestHelper.CreateAccessToken(server, maxTrafficByteCount: 50);

        // ----------
        // check: client must disconnect at runtime on traffic overflow
        // ----------
        await using var client1 = await TestHelper.CreateClient(accessToken);
        Assert.AreEqual(50, client1.RequiredSession.Status.SessionMaxTraffic);

        VhLogger.Instance.LogDebug("Test: Second try should get the AccessTrafficOverflow status.");
        await VhTestUtil.AssertEqualsWait(SessionErrorCode.AccessTrafficOverflow, async () => {
            await TestHelper.Test_Https(timeout: TimeSpan.FromMilliseconds(2000), throwError: false);
            return client1.GetSessionErrorCode();
        }, cancellationToken: TestCt);

        // ----------
        // check: client must disconnect at hello on traffic overflow
        // ----------
        await using var client2 = await TestHelper.CreateClient(accessToken, autoConnect: false);
        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() => client2.Connect(TestCt));
        Assert.AreEqual(SessionErrorCode.AccessTrafficOverflow, client1.GetSessionErrorCode());
        Assert.AreEqual(SessionErrorCode.AccessTrafficOverflow, ex.SessionResponse.ErrorCode);
    }

    [TestMethod]
    public async Task Server_maxClient_suppress_other_sessions()
    {
        var managerOptions = TestHelper.CreateFileAccessManagerOptions();
        managerOptions.SessionOptions.SyncInterval = TimeSpan.FromMilliseconds(200);

        // Create Server
        await using var server = await TestHelper.CreateServer(managerOptions);
        var token = await TestHelper.CreateAccessToken(server, maxClientCount: 2);

        // create default token with 2 client count
        await using var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        // suppress by yourself
        await using var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token, clientId: client1.Config.ClientId);

        Assert.AreEqual(SessionSuppressType.YourSelf, client2.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionErrorCode.Ok, client2.GetSessionErrorCode());

        // wait for finishing client1
        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Test: Waiting for client1 disposal.");
        await client1.WaitForState(ClientState.Disposed, TestCt, useUpdateStatus: true);
        Assert.AreEqual(SessionSuppressType.None, client1.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionErrorCode.SessionSuppressedBy, client1.GetSessionErrorCode());
        Assert.AreEqual(SessionSuppressType.YourSelf, client1.GetSessionExceptionResponse()?.SuppressedBy);

        // suppress by other (MaxTokenClient is 2)
        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Test: Creating client3.");
        await using var client3 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        await using var client4 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        // create a client with another token
        var accessTokenX = await TestHelper.CreateAccessToken(server);
        await using var clientX = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: accessTokenX);

        // wait for finishing client2
        VhLogger.Instance.LogDebug(GeneralEventId.Test, "Test: Waiting for client2 disposal.");
        await client2.WaitForState(ClientState.Disposed, TestCt, useUpdateStatus: true);

        Assert.AreEqual(SessionSuppressType.YourSelf, client2.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionErrorCode.SessionSuppressedBy, client2.GetSessionErrorCode());
        Assert.AreEqual(SessionSuppressType.Other, client2.GetSessionExceptionResponse()?.SuppressedBy);
        Assert.AreEqual(SessionErrorCode.Ok, client3.GetSessionErrorCode());
        Assert.AreEqual(SessionSuppressType.None, client3.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionSuppressType.Other, client4.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionErrorCode.Ok, client4.GetSessionErrorCode());
        Assert.AreEqual(SessionErrorCode.Ok, clientX.GetSessionErrorCode());
        Assert.AreEqual(SessionSuppressType.None, clientX.RequiredSession.Info.SuppressedTo);
    }

    [TestMethod]
    public async Task Server_maxClient_should_not_suppress_when_zero()
    {
        // Create Server
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server, 0);

        // client1
        await using var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        await using var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        await using var client3 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);

        Assert.AreEqual(SessionSuppressType.None, client3.RequiredSession.Info.SuppressedTo);
        Assert.AreEqual(SessionErrorCode.Ok, client3.GetSessionErrorCode());
    }

    [TestMethod]
    public async Task Client_should_not_suppress_itself_after_disconnect()
    {
        // Create Server
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);

        // create default token with 2 client count
        var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token);
        var serverSession1 = server.GetSession(client1);
        await client1.DisposeAsync();
        await client1.WaitForState(ClientState.Disposed, TestCt);

        // wait for the access manager to get the close before reconnecting with the same clientId; otherwise the
        // new session suppresses the not-yet-closed one. The server stops the session before it reports the close
        await VhTestUtil.AssertEqualsWait(SessionErrorCode.SessionClosed,
            () => accessManager.SessionService.Sessions[serverSession1.SessionId].ErrorCode, cancellationToken: TestCt);

        // suppress by yourself
        await using var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(),
            token: token, clientId: client1.Config.ClientId);

        Assert.AreEqual(SessionErrorCode.Ok, client1.GetSessionErrorCode());
        Assert.AreEqual(SessionSuppressType.None, client2.RequiredSession.Info.SuppressedTo);
    }

    [TestMethod]
    public async Task Client_should_get_access_info()
    {
        // Create Server
        var expired = DateTime.UtcNow.AddDays(1);
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server, maxClientCount: 2,
            expirationTime: expired,
            maxTrafficByteCount: 2_000_000,
            maxSpeedMbps: new Traffic(5, 50));

        // create default token with 2 client count
        var client1 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token);
        await client1.WaitForState(ClientState.Connected, TestCt);
        var serverSession1 = server.GetSession(client1);
        await client1.DisposeAsync();

        // client2 must see client1's last use, which client1's close moves on: the server reports the close after
        // the session stopped, and the access manager saves the use before it marks the session closed
        await VhTestUtil.AssertEqualsWait(SessionErrorCode.SessionClosed,
            () => accessManager.SessionService.Sessions[serverSession1.SessionId].ErrorCode, cancellationToken: TestCt);

        await Task.Delay(1000, TestCt);
        // remove milliseconds from time for comparison
        var time = DateTime.UtcNow;
        time = new DateTime(time.Year, time.Month, time.Day, time.Hour, time.Minute, time.Second, DateTimeKind.Utc);

        // create a new client with the same token, it should not suppress
        await using (var client2 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token)) {
            var accessInfo = client2.RequiredSession.Info.AccessInfo;
            Assert.IsNotNull(accessInfo);
            Assert.IsNull(client2.GetSessionException());
            Assert.AreEqual(SessionSuppressType.None, client2.RequiredSession.Info.SuppressedTo);
            Assert.AreEqual(2, accessInfo.MaxDeviceCount);
            Assert.AreEqual(2_000_000, accessInfo.MaxTotalTraffic);
            Assert.AreEqual(new Traffic(5, 50), accessInfo.MaxSpeedMbps);
            Assert.IsTrue(accessInfo.IsPremium);
            Assert.AreEqual(expired, accessInfo.ExpirationTime);
            Assert.IsLessThanOrEqualTo(time, accessInfo.CreatedTime);
            Assert.IsLessThanOrEqualTo(time, accessInfo.LastUsedTime, $"Diff: {(time - accessInfo.LastUsedTime).TotalSeconds}sec");

            // verify server-side TrafficMeter was configured with correct bps values converted from Mbps
            // MaxSpeedMbps(sent=5, received=50): server maps received->sent and sent->received with ReceiveSpeedGrace(1.2)
            var serverSession = server.GetSession(client2);
            var serverMaxSpeed = serverSession.TrafficMeter.MaxSpeed;
            Assert.AreEqual(50 * 1_000_000 / 8, serverMaxSpeed.Sent,
                "Server send limit should be 50 Mbps converted to bps (client download = server send).");
            Assert.AreEqual((long)(5 * 1_000_000 / 8d * 1.2), serverMaxSpeed.Received,
                "Server receive limit should be 5 Mbps * ReceiveSpeedGrace(1.2) converted to bps (client upload = server receive).");
        }

        await Task.Delay(200, TestCt);

        // create a new client with the same token, it should not suppress
        await using (var client3 = await TestHelper.CreateClient(vpnAdapter: new TestNullVpnAdapter(), token: token)) {
            var accessInfo = client3.RequiredSession.Info.AccessInfo;
            Assert.IsNotNull(accessInfo);
            Assert.IsNotNull(accessInfo);
            Assert.IsLessThan(time, accessInfo.CreatedTime);
            Assert.IsGreaterThan(time, accessInfo.LastUsedTime);
        }
    }
}