using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.WindowsVpnPlugin;
using VpnHood.Test;
using VpnHood.Test.Device;
using VpnHood.Net.VpnAdapters.Abstractions;

namespace VpnHood.AppLogic.Test.Tests;

// The Store edition's VPN back after the machine's sleep, which Windows ends: the sleep and the wake are told here, and
// the session ended as Windows ends it.
[TestClass]
[OSCondition(OperatingSystems.Windows)]
public class WindowsSleepReconnectTest : TestAppBase
{
    [TestMethod]
    public async Task A_vpn_the_sleep_ended_connects_again_after_the_wake()
    {
        await using var server = await TestHelper.CreateServer();
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter());
        await using var app = TestAppHelper.CreateClientApp(device: device);
        var vpnProfileId = app.VpnProfileService
            .ImportAccessKey((await TestHelper.CreateAccessToken(server)).ToAccessKey()).VpnProfileId;

        // a person's disconnect before the sleep is no matter, as they connected again
        await app.Connect(vpnProfileId, TestCt);
        await app.Disconnect();
        await app.Connect(vpnProfileId, TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // Windows is still ending the VPN at the wake
        using var sleepReconnect = new WindowsVpnPluginSleepReconnect(app);
        sleepReconnect.OnSuspend();
        sleepReconnect.OnWake();
        var connectCount = app.ConnectCount;
        var vpnService = device.VpnService ?? throw new InvalidOperationException("The VPN service is not running.");
        vpnService.OnStop();

        // the screen is said on again at each look, as Windows tells this machine's own at the registration
        await AssertEqualsWait(connectCount + 1, () => {
            sleepReconnect.OnDisplayChanged(isDisplayOn: true);
            return app.ConnectCount;
        });
        await app.WaitForState(AppConnectionState.Connected, TestCt);
    }

    // The person's disconnect read as Windows' end of the VPN, and the app connected after it
    [TestMethod]
    public async Task A_persons_disconnect_after_the_wake_stays()
    {
        await using var server = await TestHelper.CreateServer();
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfileId = app.VpnProfileService
            .ImportAccessKey((await TestHelper.CreateAccessToken(server)).ToAccessKey()).VpnProfileId;
        await app.Connect(vpnProfileId, TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        using var sleepReconnect = new WindowsVpnPluginSleepReconnect(app);
        sleepReconnect.OnSuspend();
        sleepReconnect.OnWake();
        sleepReconnect.OnDisplayChanged(isDisplayOn: true);
        var connectCount = app.ConnectCount;
        await app.Disconnect();

        // longer than its look at the state, once a second
        await Task.Delay(TimeSpan.FromSeconds(3), TestCt);
        sleepReconnect.OnDisplayChanged(isDisplayOn: true);
        await Task.Delay(TimeSpan.FromSeconds(1), TestCt);
        Assert.AreEqual(connectCount, app.ConnectCount);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
    }
}
