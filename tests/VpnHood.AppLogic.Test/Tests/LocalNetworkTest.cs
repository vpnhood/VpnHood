using System.Net;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.Utils;
using ProxyEndPoint = VpnHood.AppLogic.Api.Proxies.ProxyEndPoint;
using ProxyProtocol = VpnHood.AppLogic.Api.Proxies.ProxyProtocol;

namespace VpnHood.AppLogic.Test.Tests;

// Android 17 keeps an app that targets it off the local network until the person allows Nearby devices, and a connect
// to a server or a proxy there then only timed out, as if the server were down. The connect asks first, and one that
// has nothing else to reach ends with the error that says what to allow.
[TestClass]
public class LocalNetworkTest : TestAppBase
{
    private static readonly IPEndPoint LocalNetworkEndPoint = IPEndPoint.Parse("192.168.250.250:443");

    [TestMethod]
    public async Task A_refusal_ends_a_connect_to_a_server_on_the_local_network()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        OnlyAt(token, LocalNetworkEndPoint);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<LocalNetworkNotAllowedException>(() =>
            app.Connect(vpnProfile.VpnProfileId, TestCt));
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
        Assert.AreEqual(nameof(LocalNetworkNotAllowedException), app.State.LastError?.TypeName);
        // the failed connect's cleanup ends just after it throws, so the app comes back to idle a moment later
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsTrue(app.State.IsIdle);
        Assert.IsFalse(app.State.IsLocalNetworkAllowed);
    }

    [TestMethod]
    public async Task Only_the_persons_allow_may_open_the_settings()
    {
        // Android stops asking after two refusals, and only the app's settings page turns it on then: a connect that
        // asks by itself never leaves the app for that page, while the error's Allow, pressed by the person, may
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        OnlyAt(token, LocalNetworkEndPoint);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<LocalNetworkNotAllowedException>(() =>
            app.Connect(vpnProfile.VpnProfileId, TestCt));
        Assert.IsFalse(deviceUiProvider.LastLocalNetworkOpenSettings);

        Assert.IsFalse(await app.Api.Intents.RequestLocalNetwork(openSettings: true, TestCt));
        Assert.IsTrue(deviceUiProvider.LastLocalNetworkOpenSettings);
    }

    [TestMethod]
    public async Task A_grant_lets_the_connect_go_to_the_server_on_the_local_network()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        OnlyAt(token, LocalNetworkEndPoint);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = true };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the address answers nothing here, so the connect fails, but at the server, not at the question
        var ex = await Assert.ThrowsAsync<Exception>(() => app.Connect(vpnProfile.VpnProfileId, TestCt));
        Assert.IsNotInstanceOfType<LocalNetworkNotAllowedException>(ex);
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task A_refusal_leaves_the_servers_other_addresses_to_the_connect()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        token.ServerToken.HostEndPoints = [LocalNetworkEndPoint, .. token.ServerToken.HostEndPoints ?? []];
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task No_question_where_nothing_is_on_the_local_network()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(0, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task A_connect_with_no_window_fails_at_once()
    {
        // always on, or the tile: nobody to ask, and the address alone could only time out
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        OnlyAt(token, LocalNetworkEndPoint);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = true };
        await using var app = CreateApp(deviceUiProvider);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<LocalNetworkNotAllowedException>(() => app.Connect(uiContext: null,
            new ConnectOptions { VpnProfileId = vpnProfile.VpnProfileId }, TestCt));
        Assert.AreEqual(0, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task A_device_proxy_on_the_local_network_is_asked_for()
    {
        // through a proxy, the device reaches the proxy alone, whatever the server's address
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var deviceUiProvider = new TestDeviceUiProvider {
            IsLocalNetworkBlocked = true,
            LocalNetworkAnswer = false,
            DeviceProxySettings = new DeviceProxySettings { ProxyUrl = new Uri("http://192.168.250.251:8080") }
        };
        await using var app = CreateApp(deviceUiProvider);
        app.UserSettings.ProxySettings.Mode = AppProxyMode.Device;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<LocalNetworkNotAllowedException>(() =>
            app.Connect(vpnProfile.VpnProfileId, TestCt));
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
    }

    [TestMethod]
    public async Task The_persons_proxies_on_the_local_network_are_asked_for()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var deviceUiProvider = new TestDeviceUiProvider { IsLocalNetworkBlocked = true, LocalNetworkAnswer = false };
        await using var app = CreateApp(deviceUiProvider);
        app.UserSettings.ProxySettings.Mode = AppProxyMode.Manual;
        app.UserSettings.ProxySettings.AutoUpdateOptions.Url = null;
        await app.Api.ProxyEndPoints.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Socks5, Host = "192.168.250.252", Port = 1080
        }, TestCt);

        // a disabled one is not tried, so it asks for nothing
        await app.Api.ProxyEndPoints.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Socks5, Host = "203.0.113.10", Port = 1080, IsEnabled = false
        }, TestCt);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsExactlyAsync<LocalNetworkNotAllowedException>(() =>
            app.Connect(vpnProfile.VpnProfileId, TestCt));
        Assert.AreEqual(1, deviceUiProvider.LocalNetworkRequestCount);
    }

    // What the device reaches first, which the check reads, one way of connecting at a time. A name is a null hop:
    // resolved later, it may be anywhere, so it asks nothing.

    [TestMethod]
    public async Task First_hops_without_a_proxy_are_the_keys_addresses_and_its_name()
    {
        await using var app = CreateApp(new TestDeviceUiProvider());
        var token = CreateToken([LocalNetworkEndPoint, IPEndPoint.Parse("203.0.113.1:443")], isValidHostName: true);
        var profileInfo = await ImportProfile(app, token);

        var hops = await app.AppServices.LocalNetworkService.GetFirstHops(profileInfo, token, null, TestCt);
        CollectionAssert.AreEqual(new[] { LocalNetworkEndPoint.Address, IPAddress.Parse("203.0.113.1"), null },
            hops.ToArray());
    }

    [TestMethod]
    public async Task First_hops_are_the_profiles_own_addresses_where_it_has_them()
    {
        await using var app = CreateApp(new TestDeviceUiProvider());
        var token = CreateToken([IPEndPoint.Parse("203.0.113.1:443")], isValidHostName: true);
        var profileInfo = await ImportProfile(app, token);
        profileInfo = await app.Api.VpnProfiles.Update(profileInfo.VpnProfileId, new VpnProfileUpdateParams {
            CustomServerEndpoints = new Patch<string[]?>(["10.1.2.3:443"]),
            IsCustomServerEndpointsEnabled = new Patch<bool>(true)
        }, TestCt);

        var hops = await app.AppServices.LocalNetworkService.GetFirstHops(profileInfo, token, null, TestCt);
        CollectionAssert.AreEqual(new[] { IPAddress.Parse("10.1.2.3") }, hops.ToArray());
    }

    [TestMethod]
    public async Task First_hop_through_the_devices_proxy_is_the_proxy_alone()
    {
        await using var app = CreateApp(new TestDeviceUiProvider());
        var token = CreateToken([LocalNetworkEndPoint], isValidHostName: false);
        var profileInfo = await ImportProfile(app, token);

        var hops = await app.AppServices.LocalNetworkService.GetFirstHops(profileInfo, token,
            DeviceProxy("192.168.250.251"), TestCt);
        CollectionAssert.AreEqual(new[] { IPAddress.Parse("192.168.250.251") }, hops.ToArray());

        hops = await app.AppServices.LocalNetworkService.GetFirstHops(profileInfo, token, DeviceProxy("proxy.lan"),
            TestCt);
        CollectionAssert.AreEqual(new IPAddress?[] { null }, hops.ToArray());
    }

    [TestMethod]
    public async Task First_hops_through_the_proxy_list_are_its_enabled_proxies()
    {
        await using var app = CreateApp(new TestDeviceUiProvider());
        var token = CreateToken([LocalNetworkEndPoint], isValidHostName: false);
        var profileInfo = await ImportProfile(app, token);
        app.UserSettings.ProxySettings.AutoUpdateOptions.Url = null;
        await app.Api.ProxyEndPoints.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Socks5, Host = "192.168.250.252", Port = 1080
        }, TestCt);
        await app.Api.ProxyEndPoints.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Socks5, Host = "proxy.example.com", Port = 1080
        }, TestCt);
        await app.Api.ProxyEndPoints.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Socks5, Host = "203.0.113.10", Port = 1080, IsEnabled = false
        }, TestCt);

        var hops = await app.AppServices.LocalNetworkService.GetFirstHops(profileInfo, token,
            new ProxyOptions { Mode = ProxyMode.Managed }, TestCt);
        CollectionAssert.AreEquivalent(new[] { IPAddress.Parse("192.168.250.252"), null }, hops.ToArray());
    }

    private static Token CreateToken(IPEndPoint[] hostEndPoints, bool isValidHostName)
    {
        var randomId = Guid.NewGuid();
        return new Token {
            Name = "Local Network Test",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = hostEndPoints,
                CertificateHash = randomId.ToByteArray(),
                HostName = "vpn.example.com",
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = isValidHostName
            }
        };
    }

    private Task<VpnProfileInfo> ImportProfile(VpnHoodApp app, Token token)
    {
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        return app.Api.VpnProfiles.Get(vpnProfile.VpnProfileId, TestCt);
    }

    private static ProxyOptions DeviceProxy(string host)
    {
        return new ProxyOptions {
            Mode = ProxyMode.Simple,
            ProxyEndPoint = new VpnHood.Core.Proxies.Management.Abstractions.ProxyEndPoint {
                Protocol = VpnHood.Core.Proxies.Management.Abstractions.ProxyProtocol.Socks5, Host = host, Port = 1080
            }
        };
    }

    private VpnHoodApp CreateApp(IDeviceUiProvider deviceUiProvider)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.DeviceUiProvider = deviceUiProvider;
        return TestAppHelper.CreateClientApp(appOptions);
    }

    // a key that names the address alone, with no name to resolve elsewhere
    private static void OnlyAt(Token token, IPEndPoint endPoint)
    {
        token.ServerToken.HostEndPoints = [endPoint];
        token.ServerToken.IsValidHostName = false;
    }
}
