using System.Text.Json;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Test.Device;
using VpnHood.Test.Providers;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class DisconnectFailureTest : TestAppBase
{
    // A stop that failed was only logged, so the disconnect came back done with the VPN still up, and a caller that
    // went on, as a delete of the connected profile or the command line's "Disconnected.", went on with it.
    [TestMethod]
    public async Task A_disconnect_that_leaves_the_service_up_says_so()
    {
        // a service that answers every request, the disconnect too, and stays connected
        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => new ConnectedServiceMessageClient()
        };

        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await File.WriteAllTextAsync(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
            JsonSerializer.Serialize(ConnectedInfo()), TestCt);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.DisconnectOnDispose = false;
        await using var app = TestAppHelper.CreateClientApp(appOptions, device);

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => app.Disconnect());
    }

    // A stop that failed cleared the reconnect bar of the session still up, which a second try then counted again.
    [TestMethod]
    public async Task A_disconnect_that_leaves_the_service_up_keeps_its_reconnect_bar()
    {
        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => new ConnectedServiceMessageClient()
        };

        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await File.WriteAllTextAsync(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
            JsonSerializer.Serialize(ConnectedInfo()), TestCt);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.DisconnectOnDispose = false;
        await using var app = TestAppHelper.CreateClientApp(appOptions, device);
        app.SetReconnectRequired();
        Assert.IsTrue(app.State.IsReconnectRequired);

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => app.Disconnect());
        Assert.IsTrue(app.State.IsReconnectRequired);
    }

    // Where both parts fail, the kill switch's failure is the one that comes, as a block that stays leaves the person
    // offline, and the stop's is logged.
    [TestMethod]
    public async Task Where_the_stop_and_the_unblock_both_fail_the_unblocks_failure_comes()
    {
        var killSwitch = new TestVpnKillSwitch();
        using var device = new TestDevice(TestHelper, _ => new TestNullVpnAdapter()) {
            MessageClientFactory = () => new ConnectedServiceMessageClient(),
            KillSwitch = killSwitch
        };

        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await File.WriteAllTextAsync(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
            JsonSerializer.Serialize(ConnectedInfo()), TestCt);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.DisconnectOnDispose = false;
        await using var app = TestAppHelper.CreateClientApp(appOptions, device);
        app.UserSettings.KillSwitch = KillSwitchMode.UntilDisconnect;
        app.SettingsService.Save();

        killSwitch.UnblockException = new UnauthorizedAccessException("The firewall refused the change.");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => app.Disconnect());
        killSwitch.UnblockException = null;
    }

    private static ConnectionInfo ConnectedInfo()
    {
        return new ConnectionInfo {
            ClientState = ClientState.Connected,
            CreatedTime = DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = null,
            SessionStatus = null,
            Error = null
        };
    }

    private sealed class ConnectedServiceMessageClient : IMessageClient
    {
        public Task<Memory<byte>> SendAsync(Memory<byte> request, CancellationToken cancellationToken)
        {
            return Task.FromResult<Memory<byte>>(JsonSerializer.SerializeToUtf8Bytes(new ApiResponse<object> {
                ConnectionInfo = ConnectedInfo(),
                ApiError = null,
                Result = null
            }));
        }

        public void Dispose()
        {
        }
    }
}
