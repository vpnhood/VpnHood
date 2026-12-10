using System.Net;
using System.Text.Json.Nodes;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server.Access;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers.Services;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Test.Tests;

[TestClass]
public class FileAccessManagerTest : TestBase
{
    [TestMethod]
    public async Task Create_access_token_with_valid_domain()
    {
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.IsValidHostName = true;

        var accessManager = await TestHelper.CreateAccessManager(options);
        await using var server = await TestHelper.CreateServer(accessManager);

        var accessToken = await accessManager.AccessTokenService.Create(TestCt);
        var token = accessManager.GetToken(accessToken);
        Assert.AreEqual(accessManager.ServerConfig.TcpEndPointsValue.First().Port, token.ServerToken.HostPort);
        Assert.AreEqual(accessManager.ServerConfig.IsValidHostName, token.ServerToken.IsValidHostName);
        Assert.IsNull(token.ServerToken.CertificateHash);
    }

    [TestMethod]
    public async Task Crud()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.TcpEndPoints = [new IPEndPoint(IPAddress.Any, 8000)];
        fileAccessManagerOptions.PublicEndPoints = [IPEndPoint.Parse("127.0.0.1:8000")];
        var accessManager1 = await FileAccessManager.Create(storagePath, fileAccessManagerOptions, TestCt);

        //add two tokens
        var token1 = await accessManager1.CreateToken(TestCt);
        var sessionRequestEx1 = CreateSessionRequestEx(token1);
        sessionRequestEx1.ExtraData = "1234";

        var token2 = await accessManager1.AccessTokenService.Create(TestCt,
            maxSpeedMbps: new Traffic(sent: 5, received: 50));
        var sessionRequestEx2 = CreateSessionRequestEx(accessManager1.GetToken(token2));

        var token3 = await accessManager1.CreateToken(TestCt);

        // ************
        // *** TEST ***: get all tokensId
        var accessTokenDatas = await accessManager1.AccessTokenService.List(TestCt);
        Assert.Contains(x => x.AccessToken.TokenId == token1.TokenId, accessTokenDatas);
        Assert.Contains(x => x.AccessToken.TokenId == token2.TokenId, accessTokenDatas);
        Assert.Contains(x => x.AccessToken.TokenId == token3.TokenId, accessTokenDatas);
        Assert.HasCount(3, accessTokenDatas);


        // ************
        // *** TEST ***: token must be retrieved with TokenId
        var sessionResponseEx1 = await accessManager1.Session_Create(sessionRequestEx1, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, sessionResponseEx1.ErrorCode, "access has not been retrieved");

        // ************
        // *** TEST: Get AdditionalDat
        var sessionResponse = await accessManager1.Session_Get(sessionResponseEx1.SessionId,
            sessionRequestEx1.HostEndPoint, sessionRequestEx1.ClientIp, TestCt);
        Assert.AreEqual(sessionRequestEx1.ExtraData, sessionResponse.ExtraData);
        Assert.AreEqual(sessionRequestEx1.ProtocolVersion, sessionResponse.ProtocolVersion);

        // ************
        // *** TEST ***: Removing token
        await accessManager1.AccessTokenService.Delete(token1.TokenId, TestCt);
        accessTokenDatas = await accessManager1.AccessTokenService.List(TestCt);
        Assert.DoesNotContain(x => x.AccessToken.TokenId == token1.TokenId, accessTokenDatas);
        Assert.Contains(x => x.AccessToken.TokenId == token2.TokenId, accessTokenDatas);
        Assert.Contains(x => x.AccessToken.TokenId == token3.TokenId, accessTokenDatas);
        Assert.HasCount(2, accessTokenDatas);
        Assert.AreEqual(SessionErrorCode.AccessError,
            (await accessManager1.Session_Create(sessionRequestEx1, TestCt)).ErrorCode);

        // ************
        // *** TEST ***: token must be retrieved by new instance after reloading (last operation is remove)
        var accessManager2 = await FileAccessManager.Create(storagePath, fileAccessManagerOptions, TestCt);

        accessTokenDatas = await accessManager2.AccessTokenService.List(TestCt);
        Assert.Contains(x => x.AccessToken.TokenId == token2.TokenId, accessTokenDatas);
        Assert.Contains(x => x.AccessToken.TokenId == token3.TokenId, accessTokenDatas);
        Assert.HasCount(2, accessTokenDatas);

        // ************
        // *** TEST ***: token must be retrieved with TokenId
        var sessionResponseEx2 = await accessManager2.Session_Create(sessionRequestEx2, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, sessionResponseEx2.ErrorCode,
            "Access has not been retrieved");
        Assert.AreEqual(new Traffic(sent: 5, received: 50), sessionResponseEx2.AccessInfo?.MaxSpeedMbps);

        // ************
        // *** TEST ***: token must be retrieved after reloading
        await accessManager1.CreateToken(TestCt);
        var accessManager3 = await FileAccessManager.Create(storagePath, fileAccessManagerOptions, TestCt);
        accessTokenDatas = await accessManager3.AccessTokenService.List(TestCt);
        Assert.HasCount(3, accessTokenDatas);
        Assert.AreEqual(new Traffic(sent: 5, received: 50),
            accessTokenDatas.Single(x => x.AccessToken.TokenId == token2.TokenId).AccessToken.MaxSpeedMbps);
        Assert.AreEqual(SessionErrorCode.Ok, (await accessManager3.Session_Create(sessionRequestEx2, TestCt)).ErrorCode,
            "access has not been retrieved");
    }

    [TestMethod]
    public async Task AddUsage()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);

        //add token
        var token = await accessManager1.CreateToken(TestCt);
        var sessionRequestEx1 = CreateSessionRequestEx(token);

        // create a session
        var sessionResponse = await accessManager1.Session_Create(sessionRequestEx1, TestCt);
        Assert.IsNotNull(sessionResponse, "access has not been retrieved");

        // ************
        // *** TEST ***: add sent and receive bytes
        var response = await accessManager1.Session_AddUsage(sessionResponse.SessionId,
            new Traffic { Sent = 20, Received = 10 }, null, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, response.ErrorCode, response.ErrorMessage);
        Assert.AreEqual(20, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(10, response.AccessUsage?.CycleTraffic.Received);

        response = await accessManager1.Session_AddUsage(sessionResponse.SessionId,
            new Traffic { Sent = 20, Received = 10 }, null, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, response.ErrorCode, response.ErrorMessage);
        Assert.AreEqual(40, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(20, response.AccessUsage?.CycleTraffic.Received);

        response = await accessManager1.Session_Get(sessionResponse.SessionId, sessionRequestEx1.HostEndPoint,
            sessionRequestEx1.ClientIp, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, response.ErrorCode, response.ErrorMessage);
        Assert.AreEqual(40, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(20, response.AccessUsage?.CycleTraffic.Received);

        // close session
        response = await accessManager1.Session_Close(sessionResponse.SessionId,
            new Traffic { Sent = 20, Received = 10 }, TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, response.ErrorCode, response.ErrorMessage);
        Assert.AreEqual(60, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(30, response.AccessUsage?.CycleTraffic.Received);

        // check is session closed
        response = await accessManager1.Session_Get(sessionResponse.SessionId, sessionRequestEx1.HostEndPoint,
            sessionRequestEx1.ClientIp, TestCt);
        Assert.AreEqual(SessionErrorCode.SessionClosed, response.ErrorCode);
        Assert.AreEqual(60, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(30, response.AccessUsage?.CycleTraffic.Received);

        // check restore
        var accessManager2 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        response = await accessManager2.Session_Create(sessionRequestEx1, TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, response.ErrorCode);
        Assert.AreEqual(60, response.AccessUsage?.CycleTraffic.Sent);
        Assert.AreEqual(30, response.AccessUsage?.CycleTraffic.Received);
    }

    [TestMethod]
    public async Task A_token_keeps_its_new_name_after_a_restart()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        Directory.CreateDirectory(storagePath);
        var accessToken = await new AccessTokenService(storagePath).Create(TestCt, tokenName: "old name");
        await new AccessTokenService(storagePath).Update(accessToken.TokenId, "new name", TestCt);

        // a store made afresh reads it from the token's file
        var accessTokenData = await new AccessTokenService(storagePath).Get(accessToken.TokenId, TestCt);
        Assert.AreEqual("new name", accessTokenData.AccessToken.Name);
    }

    [TestMethod]
    public async Task A_failed_usage_write_leaves_the_usage_as_it_was()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        Directory.CreateDirectory(storagePath);
        var accessTokenService = new AccessTokenService(storagePath);
        var accessToken = await accessTokenService.Create(TestCt);
        await accessTokenService.AddUsage(accessToken.TokenId, new Traffic(sent: 10, received: 20), TestCt);

        // a folder where the usage file goes: its replacement fails, as a full disk's would
        var usageFilePath = Path.Combine(storagePath, accessToken.TokenId + ".usage");
        File.Delete(usageFilePath);
        Directory.CreateDirectory(usageFilePath);
        await Assert.ThrowsAsync<Exception>(() =>
            accessTokenService.AddUsage(accessToken.TokenId, new Traffic(sent: 1, received: 2), TestCt));

        var accessTokenData = await accessTokenService.Get(accessToken.TokenId, TestCt);
        Assert.AreEqual(10, accessTokenData.Usage.Sent);
        Assert.AreEqual(20, accessTokenData.Usage.Received);
    }

    [TestMethod]
    public async Task A_restart_keeps_the_end_of_a_clients_old_sessions()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var sessionRequestEx = CreateSessionRequestEx(await accessManager1.CreateToken(TestCt));

        // one client: its first session closed, its second suppressed by its third, the live one
        var closedSession = await accessManager1.Session_Create(sessionRequestEx, TestCt);
        await accessManager1.Session_Close(closedSession.SessionId, new Traffic(), TestCt);
        var suppressedSession = await accessManager1.Session_Create(sessionRequestEx, TestCt);
        var liveSession = await accessManager1.Session_Create(sessionRequestEx, TestCt);

        // a restarted server's recovery asks for every session. Loaded as live, an ended session suppressed the
        // client's live one, which the server then closed
        using var accessManager2 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var responses = await accessManager2.Session_GetAll(TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, responses.Single(x => x.SessionId == liveSession.SessionId).ErrorCode);
        Assert.AreEqual(SessionErrorCode.SessionClosed,
            responses.Single(x => x.SessionId == closedSession.SessionId).ErrorCode);
        Assert.AreEqual(SessionErrorCode.SessionSuppressedBy,
            responses.Single(x => x.SessionId == suppressedSession.SessionId).ErrorCode);
    }

    [TestMethod]
    public async Task A_used_session_times_out_from_its_last_use_not_its_creation()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var token = await accessManager1.CreateToken(TestCt, maxClientCount: 2);
        var usedSession = await accessManager1.Session_Create(CreateSessionRequestEx(token), TestCt);
        var unusedSession = await accessManager1.Session_Create(CreateSessionRequestEx(token), TestCt);

        // both made 47 hours ago, as their files hold them; a restart loads them
        var oldTime = DateTime.UtcNow.AddHours(-47);
        SetSessionTimes(accessManager1.SessionsFolderPath, usedSession.SessionId, oldTime);
        SetSessionTimes(accessManager1.SessionsFolderPath, unusedSession.SessionId, oldTime);
        using var accessManager2 = await TestHelper.CreateAccessManager(storagePath: storagePath);

        // the server's report of a session's traffic is its use; the start's recovery is none
        await accessManager2.Session_GetAll(TestCt);
        await accessManager2.Session_AddUsage(usedSession.SessionId, new Traffic { Sent = 10, Received = 10 }, null,
            TestCt);
        Assert.IsGreaterThan(DateTime.UtcNow.AddMinutes(-1), GetLastUsedTime(accessManager2, usedSession.SessionId));
        Assert.IsLessThan(oldTime.AddMinutes(1), GetLastUsedTime(accessManager2, unusedSession.SessionId));

        // a restart keeps the use
        using var accessManager3 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        Assert.IsGreaterThan(DateTime.UtcNow.AddMinutes(-1), GetLastUsedTime(accessManager3, usedSession.SessionId));
    }

    [TestMethod]
    public async Task Cleanup_removes_a_timed_out_session_with_its_file()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var token = await accessManager1.CreateToken(TestCt, maxClientCount: 3);
        var oldSession = await accessManager1.Session_Create(CreateSessionRequestEx(token), TestCt);
        var recentSession = await accessManager1.Session_Create(CreateSessionRequestEx(token), TestCt);
        var endedSession = await accessManager1.Session_Create(CreateSessionRequestEx(token), TestCt);
        await accessManager1.Session_Close(endedSession.SessionId, new Traffic(), TestCt);

        // as their files hold them: live ones unused for 49 and 47 hours, an ended one for 21; a restart loads them
        var sessionsFolderPath = accessManager1.SessionsFolderPath;
        SetSessionTimes(sessionsFolderPath, oldSession.SessionId, DateTime.UtcNow.AddHours(-49));
        SetSessionTimes(sessionsFolderPath, recentSession.SessionId, DateTime.UtcNow.AddHours(-47));
        SetSessionTimes(sessionsFolderPath, endedSession.SessionId, DateTime.UtcNow.AddHours(-21));
        using var accessManager2 = await TestHelper.CreateAccessManager(storagePath: storagePath);

        // the cleanup takes those past their timeout, files too, and keeps the other
        var sessions = accessManager2.SessionService.Sessions;
        await AssertEqualsWait(false, () => sessions.ContainsKey(oldSession.SessionId));
        await AssertEqualsWait(false, () => sessions.ContainsKey(endedSession.SessionId));
        Assert.IsTrue(sessions.ContainsKey(recentSession.SessionId));
        Assert.IsFalse(File.Exists(Path.Combine(sessionsFolderPath, $"{oldSession.SessionId}.session")));
        Assert.IsFalse(File.Exists(Path.Combine(sessionsFolderPath, $"{endedSession.SessionId}.session")));
        Assert.IsTrue(File.Exists(Path.Combine(sessionsFolderPath, $"{recentSession.SessionId}.session")));
    }

    [TestMethod]
    public async Task Udp_is_on_by_default_where_tcp_listens_on_a_port_kept_across_restarts()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());

        // settings with no UdpEndPoints: TCP's addresses, on the free port of the first start
        var options = CreateOptionsWithDefaultUdp();
        options.TcpEndPoints = null; // every address
        options.PublicEndPoints = [IPEndPoint.Parse("127.0.0.1:443")];
        using var accessManager1 = await TestHelper.CreateAccessManager(options, storagePath);
        var serverConfig = await accessManager1.Server_Configure(CreateServerInfo(freeUdpPort: 20001), TestCt);
        Assert.AreEqual("0.0.0.0:20001,[::]:20001", FormatUdpEndPoints(serverConfig));
        Assert.AreEqual("20001", await File.ReadAllTextAsync(Path.Combine(storagePath, "udp_port"), TestCt));

        // a restart keeps the port, whatever port is free then; one TCP address, one UDP address
        options = CreateOptionsWithDefaultUdp();
        using var accessManager2 = await TestHelper.CreateAccessManager(options, storagePath);
        serverConfig = await accessManager2.Server_Configure(CreateServerInfo(freeUdpPort: 30001), TestCt);
        Assert.AreEqual("127.0.0.1:20001", FormatUdpEndPoints(serverConfig));
    }

    private FileAccessManagerOptions CreateOptionsWithDefaultUdp()
    {
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.UdpEndPoints = null;
        return options;
    }

    private static string FormatUdpEndPoints(ServerConfig serverConfig)
    {
        return string.Join(",", serverConfig.UdpEndPointsValue.Select(x => x.ToString()));
    }

    [TestMethod]
    public async Task Udp_endpoints_of_the_settings_win_over_the_kept_port()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        await accessManager1.Server_Configure(CreateServerInfo(freeUdpPort: 20001), TestCt);

        // a port of their own
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.UdpEndPoints = [new IPEndPoint(IPAddress.Loopback, 5000)];
        using var accessManager2 = await TestHelper.CreateAccessManager(options, storagePath);
        var serverConfig = await accessManager2.Server_Configure(CreateServerInfo(freeUdpPort: 30001), TestCt);
        Assert.AreEqual(5000, serverConfig.UdpEndPointsValue.Single().Port);

        // port 0: the kept one
        using var accessManager3 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        serverConfig = await accessManager3.Server_Configure(CreateServerInfo(freeUdpPort: 30001), TestCt);
        Assert.AreEqual(20001, serverConfig.UdpEndPointsValue.Single().Port);

        // none: no UDP
        options = TestHelper.CreateFileAccessManagerOptions();
        options.UdpEndPoints = [];
        using var accessManager4 = await TestHelper.CreateAccessManager(options, storagePath);
        serverConfig = await accessManager4.Server_Configure(CreateServerInfo(freeUdpPort: 30001), TestCt);
        Assert.IsEmpty(serverConfig.UdpEndPointsValue);
    }

    // the IPv6 port differs, to show that both IP versions take the IPv4 one
    private static ServerInfo CreateServerInfo(int freeUdpPort)
    {
        return new ServerInfo {
            Version = new Version(1, 0),
            EnvironmentVersion = Environment.Version,
            PrivateIpAddresses = [],
            PublicIpAddresses = [],
            Status = new ServerStatus(),
            FreeUdpPortV4 = freeUdpPort,
            FreeUdpPortV6 = freeUdpPort + 1
        };
    }

    // a session's times as its file would hold them had it been made then
    private static void SetSessionTimes(string sessionsFolderPath, ulong sessionId, DateTime time)
    {
        var filePath = Path.Combine(sessionsFolderPath, $"{sessionId}.session");
        var session = JsonNode.Parse(File.ReadAllText(filePath)) ??
                      throw new InvalidOperationException("The session file is empty.");
        session["CreatedTime"] = time;
        session["LastUsedTime"] = time;
        File.WriteAllText(filePath, session.ToJsonString());
    }

    private static DateTime GetLastUsedTime(FileAccessManager accessManager, ulong sessionId)
    {
        return accessManager.SessionService.Sessions[sessionId].LastUsedTime;
    }

    // The usage of a key told none of the key's traffic in all, so the app showed a session's traffic as all the key had
    // used; and the client of a new session counted none, as it was not in yet. It tells the key's traffic and counts
    // the client. The key's end is the session's start's to tell, not the session's own end, which ends a session as
    // its own time's
    [TestMethod]
    public async Task A_sessions_usage_tells_the_keys_traffic_and_counts_its_client()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var accessManager = await FileAccessManager.Create(storagePath, TestHelper.CreateFileAccessManagerOptions(),
            TestCt);

        var expirationTime = DateTime.UtcNow.AddDays(1);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, expirationTime: expirationTime);
        var token = accessManager.GetToken(accessToken);

        var created = await accessManager.Session_Create(CreateSessionRequestEx(token), TestCt);
        Assert.AreEqual(SessionErrorCode.Ok, created.ErrorCode, created.ErrorMessage);
        Assert.AreEqual(expirationTime, created.AccessInfo?.ExpirationTime);
        Assert.IsNull(created.AccessUsage?.ExpirationTime, "A session with no end of its own ended at the key's.");
        Assert.AreEqual(1, created.AccessUsage?.ActiveClientCount);

        var used = await accessManager.Session_AddUsage(created.SessionId, new Traffic { Sent = 20, Received = 10 },
            null, TestCt);

        Assert.AreEqual(30, used.AccessUsage?.TotalTraffic.Total);
    }

    // Opens of a key at once each counted the key's live sessions without the others, so all passed a limit of one
    // client and stayed live together until a later check. The opens of a key take their turns
    [TestMethod]
    public async Task Opens_of_a_key_at_once_keep_to_its_client_limit()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var token = await accessManager.CreateToken(TestCt, maxClientCount: 1);
        var sessionRequests = Enumerable.Range(0, 32).Select(_ => CreateSessionRequestEx(token)).ToArray();

        var responses = await Task.WhenAll(sessionRequests.Select(sessionRequest =>
            Task.Run(() => accessManager.Session_Create(sessionRequest, TestCt), TestCt)));

        Assert.IsTrue(responses.All(x => x.ErrorCode == SessionErrorCode.Ok));
        Assert.AreEqual(1, accessManager.SessionService.Sessions.Values.Count(x => x.IsAlive && x.TokenId == token.TokenId),
            "More live clients than the key allows.");
    }

    // A restarted server takes a session's limits from its recovery's look-ups, which carried none, so a recovered
    // session ran with no speed limit
    [TestMethod]
    public async Task A_sessions_look_ups_carry_its_access_keys_limits()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var maxSpeedMbps = new Traffic(sent: 5, received: 50);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, maxSpeedMbps: maxSpeedMbps);
        var sessionRequestEx = CreateSessionRequestEx(accessManager.GetToken(accessToken));
        var session = await accessManager.Session_Create(sessionRequestEx, TestCt);

        var sessionResponse = await accessManager.Session_Get(session.SessionId, sessionRequestEx.HostEndPoint, null,
            TestCt);

        var recoveredSession = (await accessManager.Session_GetAll(TestCt)).Single(x => x.SessionId == session.SessionId);
        Assert.AreEqual(maxSpeedMbps, sessionResponse.AccessInfo?.MaxSpeedMbps);
        Assert.AreEqual(maxSpeedMbps, recoveredSession.AccessInfo?.MaxSpeedMbps);
    }

    // a rewarded ad's success cleared the session's timeout in memory alone, so a restart brought the timeout back
    [TestMethod]
    public async Task A_rewarded_ads_success_outlasts_a_restart()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager1 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var sessionRequestEx = CreateSessionRequestEx(await accessManager1.CreateToken(TestCt));
        sessionRequestEx.PlanId = ConnectPlanId.PremiumByRewardedAd;
        var session = await accessManager1.Session_Create(sessionRequestEx, TestCt);
        Assert.IsNotNull(accessManager1.SessionService.Sessions[session.SessionId].ExpirationTime);

        accessManager1.AddAdData("rewarded");
        await accessManager1.Session_AddUsage(session.SessionId, new Traffic(), adData: "rewarded", TestCt);
        Assert.IsNull(accessManager1.SessionService.Sessions[session.SessionId].ExpirationTime);

        using var accessManager2 = await TestHelper.CreateAccessManager(storagePath: storagePath);
        Assert.IsNull(accessManager2.SessionService.Sessions[session.SessionId].ExpirationTime);
    }

    // a key's traffic quota went in as an int of bytes, so no key above 2 GB could be made
    [TestMethod]
    public async Task An_access_key_takes_a_traffic_quota_over_2_GB()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, maxTrafficByteCount: 5_000_000_000);

        var accessTokenData = await accessManager.AccessTokenService.Get(accessToken.TokenId, TestCt);
        Assert.AreEqual(5_000_000_000, accessTokenData.AccessToken.MaxTraffic);
    }

    // A key's ad reached only the look-ups' answers, not the one that makes a session, which the server's hello takes:
    // outside the unit-test mode, a key that asks for an ad got none
    [TestMethod]
    public async Task A_new_session_asks_for_its_access_keys_ad()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var options = new FileAccessManagerOptions {
            TcpEndPoints = [IPEndPoint.Parse("127.0.0.1:8000")],
            UseExternalLocationService = false
        };
        using var accessManager = await FileAccessManager.Create(storagePath, options, TestCt);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt, adRequirement: AdRequirement.Flexible);

        var session = await accessManager.Session_Create(CreateSessionRequestEx(accessManager.GetToken(accessToken)),
            TestCt);

        Assert.AreEqual(SessionErrorCode.Ok, session.ErrorCode);
        Assert.AreEqual(AdRequirement.Flexible, session.AdRequirement);
    }

    // An error answer carried no session ID or key, and the server checks the key of a session it recovers before it
    // passes the error on: a client whose quota was used up was told "Invalid SessionKey"
    [TestMethod]
    public async Task An_error_answer_carries_the_sessions_identity()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var token = await accessManager.CreateToken(TestCt, maxTrafficByteCount: 100);
        var sessionRequestEx = CreateSessionRequestEx(token);
        var session = await accessManager.Session_Create(sessionRequestEx, TestCt);

        // the key's quota used up elsewhere, as by its other sessions, so the look is the first to find it
        await accessManager.AccessTokenService.AddUsage(token.TokenId, new Traffic(sent: 200, received: 0), TestCt);

        var response = await accessManager.Session_Get(session.SessionId, sessionRequestEx.HostEndPoint,
            sessionRequestEx.ClientIp, TestCt);
        Assert.AreEqual(SessionErrorCode.AccessTrafficOverflow, response.ErrorCode);
        Assert.AreEqual(session.SessionId, response.SessionId);
        CollectionAssert.AreEqual(session.SessionKey, response.SessionKey);
    }

    // a create that failed carried the key's ad, for a session that was never made
    [TestMethod]
    public async Task A_failed_create_carries_no_ad()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var options = new FileAccessManagerOptions {
            TcpEndPoints = [IPEndPoint.Parse("127.0.0.1:8000")],
            UseExternalLocationService = false
        };
        using var accessManager = await FileAccessManager.Create(storagePath, options, TestCt);
        var accessToken = await accessManager.AccessTokenService.Create(TestCt,
            expirationTime: DateTime.UtcNow.AddDays(-1), adRequirement: AdRequirement.Flexible);

        var response = await accessManager.Session_Create(
            CreateSessionRequestEx(accessManager.GetToken(accessToken)), TestCt);
        Assert.AreEqual(SessionErrorCode.AccessExpired, response.ErrorCode);
        Assert.AreEqual(AdRequirement.None, response.AdRequirement);

        // nor the identity of a session that never was
        Assert.AreEqual(0UL, response.SessionId);
        Assert.AreEqual(0, response.SessionKey.Length);
    }

    // A session whose file could not be written stayed admitted: the client heard of the failure, and the key's limit
    // still counted it, after another client's suppression
    [TestMethod]
    public async Task A_session_whose_file_could_not_be_written_is_no_admission()
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        using var accessManager = await TestHelper.CreateAccessManager(storagePath: storagePath);
        var token = await accessManager.CreateToken(TestCt);

        // a file where the sessions' folder is, so a session's file cannot be written, as on a full disk
        Directory.Delete(accessManager.SessionsFolderPath, recursive: true);
        await File.WriteAllTextAsync(accessManager.SessionsFolderPath, "", TestCt);

        await Assert.ThrowsAsync<Exception>(() => accessManager.Session_Create(CreateSessionRequestEx(token), TestCt));
        Assert.AreEqual(0, accessManager.SessionService.Sessions.Count);
    }

    // a negative quota read as used up, so the key was refused at its first connect, and a negative device count
    // failed every connect
    [TestMethod]
    public async Task An_access_key_refuses_a_negative_quota_or_device_count()
    {
        using var accessManager = await TestHelper.CreateAccessManager();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            accessManager.AccessTokenService.Create(TestCt, maxTrafficByteCount: -1));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() =>
            accessManager.AccessTokenService.Create(TestCt, maxClientCount: -1));
    }

    public SessionRequestEx CreateSessionRequestEx(Token token, string? clientId = null)
    {
        clientId ??= Guid.NewGuid().ToString();
        return new SessionRequestEx {
            TokenId = token.TokenId,
            ClientInfo = new ClientInfo {
                ClientId = clientId,
                UserAgent = "Test",
                ClientVersion = "1.0.0",
                MinProtocolVersion = 5,
                MaxProtocolVersion = 6
            },
            ProtocolVersion = 5,
            HostEndPoint = token.ServerToken.HostEndPoints!.First(),
            EncryptedClientId = VhUtils.EncryptClientId(clientId, token.Secret),
            ClientIp = null,
            ExtraData = null
        };
    }
}