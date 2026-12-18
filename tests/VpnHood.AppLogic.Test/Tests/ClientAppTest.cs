using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test;
using VpnHood.Test.Device;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;
using HttpMethod = WatsonWebserver.Core.HttpMethod;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class ClientAppTest : TestAppBase
{
    [TestMethod]
    public async Task State_Diagnose_info()
    {
        // create server
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        // create app; this test asserts State.LogExists, so it keeps the log service enabled
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.LogServiceOptions.Enabled = true;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var vpnProfile1 = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // ************
        // Test: With diagnose
        await app.Connect(vpnProfile1.VpnProfileId, diagnose: true, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt, 10000);
        await app.Disconnect();
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsTrue(app.State.LogExists);
        Assert.IsTrue(app.State.HasDiagnoseRequested);
        Assert.IsTrue(app.State.IsIdle);
        Assert.AreEqual(nameof(NoErrorFoundException), app.State.LastError?.TypeName);

        app.ClearLastError();
        Assert.IsFalse(app.State.HasDiagnoseRequested);
        Assert.IsNull(app.State.LastError);

        // ************
        // Test: Without diagnose
        await app.Connect(vpnProfile1.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Disconnect();
        await app.WaitForState(AppConnectionState.None, TestCt);

        Assert.IsTrue(app.State.IsIdle);
        Assert.IsFalse(app.State.HasDiagnoseRequested);
        Assert.IsTrue(app.State.LogExists);
    }

    // A head whose product names no IP-location data - a fork without the package: the app starts
    // with no local location lookup, offers no country split, and connects.
    [TestMethod]
    public async Task Runs_without_ip_location_asset()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.IpLocationZipAsset = null;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.IsNull(app.IpRangeLocationProvider);
        Assert.IsFalse(app.Descriptor.IsSplitCountrySupported);

        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Disconnect();
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsNull(app.State.LastError);
    }

    [TestMethod]
    public async Task State_Error_Unreachable_Server()
    {
        // create server
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        token.ServerToken.HostEndPoints = [IPEndPoint.Parse("10.10.10.99:443")];

        // create app; this test asserts State.LogExists, so it keeps the log service enabled
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.LogServiceOptions.Enabled = true;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await Assert.ThrowsExactlyAsync<UnreachableServerException>(() => app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken));

        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsTrue(app.State.LogExists);
        Assert.IsFalse(app.State.HasDiagnoseRequested);
        Assert.IsNotNull(app.State.LastError);
    }


    [TestMethod]
    public async Task State_Waiting()
    {
        // create Access Manager and token
        using var accessManager = await TestHelper.CreateAccessManager();
        var token = await TestHelper.CreateAccessToken(accessManager);

        // create server
        await using var server1 = await TestHelper.CreateServer(accessManager);

        // create app & connect
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.Transport.SessionTimeout = TimeSpan.FromSeconds(20);
        appOptions.Transport.UnstableTimeout = TimeSpan.FromSeconds(1);
        appOptions.Transport.AutoWaitTimeout = TimeSpan.FromSeconds(2);
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: TestHelper.CreateDevice());
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // dispose server and wait for waiting state
        // UnstableTimeout only lower-bounds the Waiting transition: it fires on the next request
        // failure after the timeout, and that cadence is paced by the retry backoff — measured ~5s
        // from server loss to app-side observation, so the default 5s assert window is too tight
        // ReSharper disable once DisposeOnUsingVariable
        await server1.DisposeAsync();
        await VhTestUtil.AssertEqualsWait(AppConnectionState.Waiting, async () => {
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
            return app.State.ConnectionState;
        }, timeout: 15_000, cancellationToken: TestContext.CancellationToken);

        // start a new server & waiting for connected state
        // reconnect waits out AutoWaitTimeout pause cycles and the retry backoff before it can succeed
        await using var server2 = await TestHelper.CreateServer(accessManager);
        await VhTestUtil.AssertEqualsWait(AppConnectionState.Connected, async () => {
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
            return app.State.ConnectionState;
        }, timeout: 15_000, cancellationToken: TestContext.CancellationToken);
    }


    [TestMethod]
    public async Task Connect_fail_ConnectionTimeoutException()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        // create device
        using var testDevice = TestHelper.CreateNullDevice();
        testDevice.StartServiceDelay = TimeSpan.FromSeconds(100);

        // create app
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.ConnectTimeout = TimeSpan.FromSeconds(1);
        await using var app = TestAppHelper.CreateClientApp(appOptions, testDevice);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<ConnectionTimeoutException>(() => app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken));
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.AreEqual(nameof(ConnectionTimeoutException), app.State.LastError?.TypeName);
    }

    [TestMethod]
    public async Task Connect_fail_retried_shows_no_error()
    {
        // no network yet, as at a wake: the VPN service fails, and the diagnosis would say NoInternet
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        token.ServerToken.HostEndPoints = [MockEps.HttpV4EndPointInvalid];
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AutoDiagnose = true;
        appOptions.ConnectTimeout = TimeSpan.FromSeconds(30);
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        app.Diagnoser.TestHttpUris = [MockEps.HttpUrlInvalid];
        app.Diagnoser.TestNsIpEndPoints = [MockEps.HttpV4EndPointInvalid];
        app.Diagnoser.TestPingIpAddresses = [MockEps.IpInvalid];

        // its caller tries again, so neither the app's error nor the VPN service's is shown, and no diagnosis
        // words it
        var ex = await Assert.ThrowsAsync<Exception>(() => app.Connect(uiContext: null,
            new ConnectOptions { VpnProfileId = vpnProfile.VpnProfileId, IsRetried = true }, TestCt));
        Assert.IsNotInstanceOfType<NoInternetException>(ex);
        Assert.IsTrue(app.State.IsIdle);
        Assert.IsNull(app.State.LastError);
    }


    [TestMethod]
    public async Task Connected_Disconnected_success()
    {
        // create server
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        // create app; this test asserts State.LogExists, so it keeps the log service enabled
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.LogServiceOptions.Enabled = true;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: TestAppHelper.CreateDevice());
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // get data through tunnel
        await TestHelper.Test_Https();

        Assert.IsTrue(app.State.LogExists);
        Assert.IsFalse(app.State.HasDiagnoseRequested);
        Assert.IsNull(app.State.LastError);
        Assert.IsFalse(app.State.IsIdle);

        // test disconnect
        await app.Disconnect();
        await app.WaitForState(AppConnectionState.None, TestCt);
    }

    // the servers' records tell one app, and its build, from another by these two
    [TestMethod]
    public async Task The_servers_get_the_apps_id_and_its_base()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);

        await using var app = TestAppHelper.CreateClientApp(device: TestAppHelper.CreateDevice());
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        var clientInfo = accessManager.LastClientInfo ?? throw new InvalidOperationException("No hello came.");
        Assert.AreEqual("com.vpnhood.client.test", clientInfo.AppId);
        Assert.AreEqual("com.vpnhood.client", clientInfo.AppIdBase);
        Assert.IsNull(clientInfo.BillingStoreId, "an app with no in-app purchasing names no store");
    }

    // the servers may tell by it the store an app sells through, as a store's rules differ from the website's
    [TestMethod]
    public async Task The_servers_get_the_apps_store()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);

        var appOptions = TestAppHelper.CreateAppOptions();
        var accountProvider = new TestAccountProvider();
        accountProvider.TestBillingProvider.ProviderId = StoreIds.GalaxyStore;
        appOptions.AccountProvider = accountProvider;
        await using var app = TestAppHelper.CreateClientApp(appOptions, device: TestAppHelper.CreateDevice());
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        var clientInfo = accessManager.LastClientInfo ?? throw new InvalidOperationException("No hello came.");
        Assert.AreEqual(StoreIds.GalaxyStore, clientInfo.BillingStoreId);
    }

    [TestMethod]
    public async Task update_server_token_url_from_server()
    {
        // create Access Manager and token
        using var accessManager = await TestHelper.CreateAccessManager();
        var token = await TestHelper.CreateAccessToken(accessManager);

        // Update ServerTokenUrl after token creation
        const string newTokenUrl = "http://127.0.0.100:6000";
        accessManager.ServerConfig.ServerTokenUrls = [newTokenUrl];
        // Updating the URL keeps this farm's key: protocol 15 proves it before hello can return the new URL.
        await accessManager.ClearCache(TestCt);

        // create server and app
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile1 = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // wait for connect
        await app.Connect(vpnProfile1.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        Assert.AreEqual(accessManager.ServerConfig.ServerTokenUrls.First(),
            app.VpnProfileService.GetToken(token.TokenId).ServerToken.Urls?.First());

        CollectionAssert.AreEqual(accessManager.ServerConfig.ServerSecret,
            app.VpnProfileService.GetToken(token.TokenId).ServerToken.Secret);

        // code should not exist any return objects
        Assert.AreNotEqual(true, app.State.LastError?.Data.ContainsKey("AccessCode"));
    }

    [TestMethod]
    public async Task update_token_from_server()
    {
        // create Access Manager and token
        using var accessManager = await TestHelper.CreateAccessManager();
        var token = await TestHelper.CreateAccessToken(accessManager, expirationTime: DateTime.UtcNow.AddDays(-1));
        var orgTokenName = token.Name;

        // Update ServerTokenUrl after token creation
        token.Name = Guid.NewGuid().ToString();

        // create server and app
        await using var server = await TestHelper.CreateServer(accessManager);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile1 = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // wait for connect error
        var ex = await Assert.ThrowsExactlyAsync<SessionException>(() => app.Connect(vpnProfile1.VpnProfileId, cancellationToken: TestContext.CancellationToken));
        Assert.AreEqual(SessionErrorCode.AccessExpired, ex.SessionResponse.ErrorCode);

        // token name must be updated
        var token2 = app.VpnProfileService.GetToken(token.TokenId);
        Assert.AreEqual(orgTokenName, token2.Name);
    }

    [TestMethod]
    public async Task update_server_token_from_server_token_url()
    {
        // create update webserver
        var endPoint1 = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var endPoint2 = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);

        // create server1
        var tcpEndPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var fileAccessManagerOptions1 = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions1.TcpEndPoints = [tcpEndPoint];
        fileAccessManagerOptions1.ServerTokenUrls = [$"http://{endPoint1}/accesskey", $"http://{endPoint2}/accesskey"];
        using var accessManager1 = await TestHelper.CreateAccessManager(fileAccessManagerOptions1);
        await using var server1 = await TestHelper.CreateServer(accessManager1);
        var token1 = await TestHelper.CreateAccessToken(server1);
        // ReSharper disable once DisposeOnUsingVariable
        await server1.DisposeAsync();

        // create server 2
        await Task.Delay(1100, TestContext.CancellationToken); // wait for new CreatedTime
        fileAccessManagerOptions1.TcpEndPoints = [TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback)];
        var accessManager2 = await TestHelper.CreateAccessManager(storagePath: accessManager1.StoragePath,
            options: fileAccessManagerOptions1);
        await using var server2 = await TestHelper.CreateServer(accessManager2);
        var token2 = await TestHelper.CreateAccessToken(server2);

        //update web server enc_server_token
        var isTokenRetrieved = false;

        var settings1 = new WebserverSettings(endPoint1.Address.ToString(), endPoint1.Port);
        using var webServer1 = new WebserverLite(settings1, x => x.SendPlainText("", 404));
        webServer1
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                isTokenRetrieved = true;
                await ctx.SendPlainText("something_wrong");
            });

        var settings2 = new WebserverSettings(endPoint2.Address.ToString(), endPoint2.Port);
        using var webServer2 = new WebserverLite(settings2, x => x.SendPlainText("", 404));
        webServer2
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                isTokenRetrieved = true;
                await ctx.SendPlainText(token2.ServerToken.Encrypt());
            });

        _ = webServer1.StartAsync(TestContext.CancellationToken);
        _ = webServer2.StartAsync(TestContext.CancellationToken);

        // connect
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token1.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken);

        Assert.IsTrue(isTokenRetrieved);
        Assert.AreNotEqual(token1.ServerToken.CreatedTime, token2.ServerToken.CreatedTime);
        Assert.AreEqual(token2.ServerToken.CreatedTime,
            app.VpnProfileService.GetToken(token1.TokenId).ServerToken.CreatedTime);
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // An answer in flight from an update link that a reissued key had dropped was taken, under the same secret: that link
    // is no longer the key's, and its server could send the app elsewhere. An answer counts only from a link the key lists
    [TestMethod]
    public async Task An_update_from_a_link_the_key_dropped_is_not_taken()
    {
        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var randomId = Guid.NewGuid();
        var token = new Token {
            Name = "Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow.AddDays(-2),
                IsValidHostName = false,
                Urls = [$"http://{endPoint}/accesskey"]
            }
        };

        // the link's answer, newer than any copy of the key, held until the key is reissued without the link
        var linkAnswer = JsonUtils.JsonClone(token.ServerToken);
        linkAnswer.CreatedTime = DateTime.UtcNow;
        linkAnswer.HostName = "elsewhere.example";
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answerGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));
        webServer.AddRouteMapper(allowAnyOrigin: true).AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
            asked.TrySetResult();
            await answerGate.Task;
            await ctx.SendPlainText(linkAnswer.Encrypt());
        });
        _ = webServer.StartAsync(TestCt);

        await using var app = TestAppHelper.CreateClientApp();
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var update = app.VpnProfileService.UpdateServerTokenByUrls(token, TestCt);
        try {
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            var reissued = JsonUtils.JsonClone(token);
            reissued.ServerToken.CreatedTime = DateTime.UtcNow.AddDays(-1);
            reissued.ServerToken.Urls = [];
            app.VpnProfileService.ImportAccessKey(reissued.ToAccessKey());
        }
        finally {
            answerGate.TrySetResult();
        }

        Assert.IsFalse(await update.WaitAsync(TimeSpan.FromSeconds(30), TestCt));
        Assert.AreNotEqual(linkAnswer.HostName, app.VpnProfileService.GetToken(token.TokenId).ServerToken.HostName);
    }

    // Anyone on the way could answer a plain http update link, and the secret that encrypts the update is in every copy of
    // the key: the app asks only https links and those to the device itself
    [TestMethod]
    public async Task An_update_link_over_plain_http_to_another_host_is_not_asked()
    {
        // the link on the machine's own LAN address: plain http that is not loopback, counting the asks
        var lanAddresses = await IPAddressUtil.GetLanAddresses(AddressFamily.InterNetwork);
        if (lanAddresses.Count == 0)
            Assert.Inconclusive("This machine has no LAN address.");

        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(lanAddresses[0]);
        var tokenAsks = 0;
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));

        webServer
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                Interlocked.Increment(ref tokenAsks);
                await ctx.SendPlainText("something_wrong");
            });

        _ = webServer.StartAsync(TestContext.CancellationToken);

        // a key whose server is gone, so the connect fails and the app turns to the key's update links
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.ServerTokenUrls = [$"http://{endPoint}/accesskey"];
        using var accessManager = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        // ReSharper disable once DisposeOnUsingVariable
        await server.DisposeAsync();

        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await Assert.ThrowsAsync<Exception>(() =>
            app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken));

        Assert.AreEqual(0, tokenAsks);
    }

    // A loopback link's answer may be a redirect off the device, which the app followed over plain http, so the update
    // could come from anyone on the way, and send the app to their server
    [TestMethod]
    public async Task A_loopback_update_link_follows_no_redirect()
    {
        // the redirect's place: plain http on the machine's own LAN address, which answers with a newer token
        var lanAddresses = await IPAddressUtil.GetLanAddresses(AddressFamily.InterNetwork);
        if (lanAddresses.Count == 0)
            Assert.Inconclusive("This machine has no LAN address.");

        var token = TestAppHelper.CreateOfflineToken();
        var newServerToken = JsonUtils.JsonClone(token.ServerToken);
        newServerToken.CreatedTime = token.ServerToken.CreatedTime.AddMinutes(1);
        var lanEndPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(lanAddresses[0]);
        var tokenAsks = 0;
        using var lanServer = new WebserverLite(new WebserverSettings(lanEndPoint.Address.ToString(), lanEndPoint.Port),
            x => x.SendPlainText("", 404));
        lanServer
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                Interlocked.Increment(ref tokenAsks);
                await ctx.SendPlainText(newServerToken.Encrypt());
            });
        _ = lanServer.StartAsync(TestCt);

        // the key's link, on the device itself, which answers with a redirect there
        using var redirectListener = new TcpListener(IPAddress.Loopback, 0);
        redirectListener.Start();
        _ = AnswerWithRedirect(redirectListener, $"http://{lanEndPoint}/accesskey", TestCt);
        token.ServerToken.Urls = [$"http://{redirectListener.LocalEndpoint}/accesskey"];

        await using var app = TestAppHelper.CreateClientApp();
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        Assert.IsFalse(await app.VpnProfileService.UpdateServerTokenByUrls(token, TestCt));
        Assert.AreEqual(0, tokenAsks);
        Assert.AreEqual(token.ServerToken.CreatedTime,
            app.VpnProfileService.GetToken(token.TokenId).ServerToken.CreatedTime);
    }

    // each request answered with a redirect to the location
    private static async Task AnswerWithRedirect(TcpListener listener, string location,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested) {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken);
            await using var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096], cancellationToken);
            var answer = "HTTP/1.1 302 Found\r\n" + $"Location: {location}\r\n" +
                         "Content-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), cancellationToken);
        }
    }

    // the link's answer was taken by the token the update began with, so a profile deleted while it waited came back
    [TestMethod]
    public async Task An_update_that_lands_after_its_profile_went_brings_nothing_back()
    {
        var token = TestAppHelper.CreateOfflineToken();
        var newServerToken = JsonUtils.JsonClone(token.ServerToken);
        newServerToken.CreatedTime = token.ServerToken.CreatedTime.AddMinutes(1);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answerGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));
        webServer
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                asked.TrySetResult();
                await answerGate.Task;
                await ctx.SendPlainText(newServerToken.Encrypt());
            });
        _ = webServer.StartAsync(TestCt);
        token.ServerToken.Urls = [$"http://{endPoint}/accesskey"];

        // the profile goes while the link's answer is on its way
        await using var app = TestAppHelper.CreateClientApp();
        var profile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var update = app.VpnProfileService.UpdateServerTokenByUrls(token, TestCt);
        await asked.Task.WaitAsync(TestCt);
        app.VpnProfileService.Delete(profile.VpnProfileId);
        answerGate.TrySetResult();

        Assert.IsFalse(await update.WaitAsync(TestCt));
        Assert.IsNull(app.VpnProfileService.FindByTokenId(token.TokenId), "The deleted profile came back.");
    }

    // the same, where the key is imported again meanwhile with a secret of its own: the answer was read with the old
    // key's secret, and replaced the new key's server
    [TestMethod]
    public async Task An_update_read_with_a_secret_the_key_no_longer_holds_is_refused()
    {
        var token = TestAppHelper.CreateOfflineToken();
        var newServerToken = JsonUtils.JsonClone(token.ServerToken);
        newServerToken.CreatedTime = token.ServerToken.CreatedTime.AddMinutes(1);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answerGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));
        webServer
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                asked.TrySetResult();
                await answerGate.Task;
                await ctx.SendPlainText(newServerToken.Encrypt());
            });
        _ = webServer.StartAsync(TestCt);
        token.ServerToken.Urls = [$"http://{endPoint}/accesskey"];

        // the key comes again, its server's secret another, while the link's answer is on its way
        await using var app = TestAppHelper.CreateClientApp();
        app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        var update = app.VpnProfileService.UpdateServerTokenByUrls(token, TestCt);
        await asked.Task.WaitAsync(TestCt);
        var reissuedToken = JsonUtils.JsonClone(token);
        reissuedToken.ServerToken.Secret = Guid.NewGuid().ToByteArray();
        app.VpnProfileService.ImportAccessKey(reissuedToken.ToAccessKey());
        answerGate.TrySetResult();

        Assert.IsFalse(await update.WaitAsync(TestCt));
        Assert.AreEqual(token.ServerToken.CreatedTime,
            app.VpnProfileService.GetToken(token.TokenId).ServerToken.CreatedTime, "The old key's answer was taken.");
    }

    // The person's no at the OS's VPN prompt ends the connect: the retry with a token from the server's
    // urls is for a server that failed, and would only show the prompt again.
    [TestMethod]
    public async Task A_cancelled_vpn_prompt_is_not_asked_again_with_a_new_token()
    {
        // the token's url, counting the asks
        var endPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var tokenAsks = 0;
        using var webServer = new WebserverLite(new WebserverSettings(endPoint.Address.ToString(), endPoint.Port),
            x => x.SendPlainText("", 404));
        webServer
            .AddRouteMapper(allowAnyOrigin: true)
            .AddStatic(HttpMethod.GET, "/accesskey", async ctx => {
                Interlocked.Increment(ref tokenAsks);
                await ctx.SendPlainText("something_wrong");
            });
        _ = webServer.StartAsync(TestContext.CancellationToken);

        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.ServerTokenUrls = [$"http://{endPoint}/accesskey"];
        using var accessManager = await TestHelper.CreateAccessManager(fileAccessManagerOptions);
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);

        // the person says no every time the prompt shows
        var prompts = 0;
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            RequestVpnServiceHandler = _ => {
                Interlocked.Increment(ref prompts);
                return Task.FromException(new UserCanceledException("VPN permission has been rejected."));
            }
        };
        await using var app = TestAppHelper.CreateClientApp(device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<UserCanceledException>(() =>
            app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken));
        Assert.AreEqual(1, prompts);
        Assert.AreEqual(0, tokenAsks);
    }

    [TestMethod]
    public async Task Change_server_while_connected()
    {
        await using var server1 = await TestHelper.CreateServer();
        await using var server2 = await TestHelper.CreateServer();

        var token1 = await TestHelper.CreateAccessToken(server1);
        var token2 = await TestHelper.CreateAccessToken(server2);

        // connect
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile1 = app.VpnProfileService.ImportAccessKey(token1.ToAccessKey());
        var vpnProfile2 = app.VpnProfileService.ImportAccessKey(token2.ToAccessKey());

        await app.Connect(vpnProfile1.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        await app.Connect(vpnProfile2.VpnProfileId, cancellationToken: TestContext.CancellationToken);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState,
            "Could not connect to new server!");
    }


    [TestMethod]
    public async Task Premium_token_must_create_premium_session()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, diagnose: true, cancellationToken: TestContext.CancellationToken);


        Assert.IsTrue(app.State.VpnProfile?.IsPremium);
        Assert.IsTrue(app.State.SessionInfo?.IsPremiumSession);
    }

    [TestMethod]
    public async Task ServerLocation_must_reset_to_default_for_no_server_error()
    {
        // Create Server 1
        using var accessManager = await TestHelper.CreateAccessManager(serverLocation: "US/california");
        await using var server = await TestHelper.CreateServer(accessManager);

        // Create Client
        var token = await accessManager.CreateToken(TestCt);
        token.ServerToken.ServerLocations = ["US", "FR/Paris"];

        // Create App
        await using var clientApp = TestAppHelper.CreateClientApp();
        var vpnProfile = clientApp.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        clientApp.VpnProfileService.Update(vpnProfile.VpnProfileId, new VpnProfileUpdateParams {
            SelectedLocation = "FR/Paris"
        });

        // Connect
        try {
            await clientApp.Connect(vpnProfile.VpnProfileId, cancellationToken: TestContext.CancellationToken);
            Assert.Fail("SessionException was expected.");
        }
        catch (SessionException ex) {
            Assert.AreEqual(SessionErrorCode.NoServerAvailable, ex.SessionResponse.ErrorCode);
        }

        // reload vpnProfile
        vpnProfile = clientApp.VpnProfileService.Get(vpnProfile.VpnProfileId);
        Assert.IsTrue(vpnProfile.ToInfo(clientApp.Descriptor).SelectedLocationInfo?.IsAuto);
    }

    [TestMethod]
    public async Task User_review_flow()
    {
        // create manager
        var accessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        accessManagerOptions.SessionOptions.SyncInterval = TimeSpan.FromMilliseconds(200);
        accessManagerOptions.SessionOptions.SyncCacheSize = 50;
        using var accessManager = await TestHelper.CreateAccessManager(accessManagerOptions);

        // create server
        await using var server = await TestHelper.CreateServer(accessManager);

        // create app
        var testUserReviewProvider = new TestAppUserReviewProvider();
        var token = await accessManager.CreateToken(TestCt);
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.UserReviewProvider = testUserReviewProvider;
        appOptions.AllowRecommendUserReviewByServer = true;
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions, device: TestHelper.CreateDevice());
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);

        // access manager set UserReviewRecommended
        Assert.IsFalse(testUserReviewProvider.IsReviewRequested);
        accessManager.UserReviewRecommended = 2;

        // traffic on every try: a request held up past its 100 ms carries none, and the status job (every
        // 200 ms here) may report the bytes before the forced sync does
        await VhTestUtil.AssertEqualsWait(1, async () => {
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
            return await server.SessionManager.Sync(true, TestCt);
        }, cancellationToken: TestContext.CancellationToken);
        await VhTestUtil.AssertEqualsWait(1, async () => {
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
            return await server.SessionManager.Sync(true, TestCt);
        }, cancellationToken: TestContext.CancellationToken);
        await app.ForceUpdateState(TestCt);

        // after client disconnect it should see rating recommended
        await app.Disconnect();

        // client set rating
        Assert.AreEqual(accessManager.UserReviewRecommended, app.State.UserReviewRecommended);

        // UserReviewRecommended must be reset
        var beforeSetRateTime = FastDateTime.UtcNow;
        app.SetUserReview(3, "message");
        Assert.AreEqual(0, app.State.UserReviewRecommended, "It must be reset after rating.");
        Assert.IsTrue(app.Settings.UserReview?.Time >= beforeSetRateTime);
        Assert.AreEqual(3, app.Settings.UserReview?.Rating);
        Assert.AreEqual(app.Descriptor.Version, app.Settings.UserReview?.AppVersion);

        // Connect again then access manager should receive result
        Assert.IsNull(accessManager.UserReview);
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        Assert.IsNotNull(accessManager.UserReview);
        Assert.AreEqual(3, accessManager.UserReview.Rating);
        Assert.AreEqual(app.Descriptor.Version, accessManager.UserReview.AppVersion);
        Assert.IsGreaterThanOrEqualTo(beforeSetRateTime, accessManager.UserReview.Time);
    }

    // the session's own copy of its location took the converter's default, and said one region where the key has two
    // in the country, which the state's own copy said right
    [TestMethod]
    public async Task The_sessions_location_says_its_country_has_regions()
    {
        using var accessManager = await TestHelper.CreateAccessManager(serverLocation: "US/california");
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await accessManager.CreateToken(TestCt);
        token.ServerToken.ServerLocations = ["US/california", "US/texas"];

        // whichever the automatic choice names, this server takes it
        foreach (var serverLocation in new[] { "*/*", "US/*", "US/california" })
            accessManager.ServerLocations[serverLocation] = null;

        await using var clientApp = TestAppHelper.CreateClientApp();
        var vpnProfile = clientApp.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await clientApp.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await clientApp.WaitForState(AppConnectionState.Connected, TestCt);

        var state = clientApp.State;
        Assert.IsTrue(state.ServerLocationInfo?.HasMultipleRegions, "the state's own copy");
        Assert.IsTrue(state.SessionInfo?.ServerLocationInfo?.HasMultipleRegions);
    }

    // A save that cleared the country kept the one before it in force until a restart. A run that starts with the
    // country stored is the hard case: until its first save, the settings' old copy is the new one itself.
    [TestMethod]
    [DoNotParallelize] // sets the process-wide AppRegionInfo
    public async Task A_cleared_country_gives_the_device_region_back()
    {
        var country = RegionInfo.CurrentRegion.Name == "JP" ? "FR" : "JP";
        var appOptions = TestAppHelper.CreateAppOptions();
        try {
            await using (var firstRun = TestAppHelper.CreateClientApp(appOptions)) {
                firstRun.UserSettings.CountryCode = country;
                firstRun.SettingsService.Save();
            }

            await using var app = TestAppHelper.CreateClientApp(
                TestAppHelper.CreateAppOptions(storagePath: appOptions.StorageFolderPath));

            Assert.AreEqual(country, AppRegionInfo.CurrentRegion.Name, "the stored country at the start");

            app.UserSettings.CountryCode = null;
            app.SettingsService.Save();
            Assert.AreEqual(RegionInfo.CurrentRegion.Name, AppRegionInfo.CurrentRegion.Name);
        }
        finally {
            AppRegionInfo.Reset();
        }
    }

    // a UI's copy of the settings older than the server's report wrote its country over the server's, and the app
    // lost the region at the next start: the country is the server's word
    [TestMethod]
    [DoNotParallelize] // sets the process-wide AppRegionInfo
    public async Task A_ui_save_keeps_the_country_the_server_reported()
    {
        var country = RegionInfo.CurrentRegion.Name == "JP" ? "FR" : "JP";
        await using var app = TestAppHelper.CreateClientApp();
        try {
            var uiCopy = JsonUtils.JsonClone(app.UserSettings);
            app.UserSettings.CountryCode = country; // as the server reports it
            app.SettingsService.Save();

            uiCopy.CultureCode = "fa";
            await app.Api.App.SetUserSettings(uiCopy, TestCt);

            Assert.AreEqual("fa", app.UserSettings.CultureCode, "the rest of the save stands");
            Assert.AreEqual(country, app.UserSettings.CountryCode);
            Assert.AreEqual(country, AppRegionInfo.CurrentRegion.Name);
        }
        finally {
            AppRegionInfo.Reset();
        }
    }

    // In the app's own process the API handed out the settings object the app holds, and kept the one it was given:
    // a UI's change took effect unsaved, before the save or after it.
    [TestMethod]
    public async Task The_settings_a_ui_reads_and_saves_are_copies()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var settings = (await app.Api.App.GetInfo(TestCt)).UserSettings;
        settings.IsQuickLaunchPrompted = !app.UserSettings.IsQuickLaunchPrompted;
        Assert.AreNotEqual(settings.IsQuickLaunchPrompted, app.UserSettings.IsQuickLaunchPrompted, "a read copy");

        await app.Api.App.SetUserSettings(settings, TestCt);
        Assert.AreEqual(settings.IsQuickLaunchPrompted, app.UserSettings.IsQuickLaunchPrompted, "the save");

        settings.IsQuickLaunchPrompted = !settings.IsQuickLaunchPrompted;
        Assert.AreNotEqual(settings.IsQuickLaunchPrompted, app.UserSettings.IsQuickLaunchPrompted, "a saved copy");
    }
}
