using VpnHood.AppLogic.Api.App;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Test;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// A disconnect while the VPN service is still coming up: the device has been asked for the service, which comes up all
// the same, and is told to stop.
[TestClass]
public class DisconnectWhileStartingTest : TestAppBase
{
    // The start's end wrote its own Disposed, so the stop asked nothing, and the service the device had been asked for
    // came up and connected after the person's disconnect
    [TestMethod]
    public async Task A_disconnect_while_the_service_comes_up_stops_it()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            StartServiceDelay = TimeSpan.FromSeconds(1)
        };
        await using var app = TestAppHelper.CreateClientApp(device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the person disconnects once the device was asked for the service, before it is up
        var connect = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await AssertEqualsWait(1, () => device.StartVpnServiceCount);
        await app.Disconnect();
        await IgnoreCancel(connect);

        // the service came up meanwhile, and connected nothing
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestCt);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
        Assert.AreNotEqual(ClientState.Connected, device.VpnService?.LastClient?.State,
            "The service connected after the disconnect.");
    }

    // The host took a connect for the end of every stop before it, so a stop that reached a service still to connect,
    // as Android makes it before it asks for the connect, was undone by that connect
    [TestMethod]
    public async Task A_disconnect_that_reaches_the_service_before_its_connect_stops_it()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var connectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { ConnectGate = connectGate.Task };
        await using var app = TestAppHelper.CreateClientApp(device: device);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the service is made and listens, its connect still to come, when the person disconnects
        var connect = app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await device.ConnectHeld.WaitAsync(TestCt);
        await app.Disconnect();
        await IgnoreCancel(connect);

        // the service's connect comes now, and connects nothing
        device.ConnectGate = null;
        connectGate.TrySetResult();
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestCt);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
        Assert.IsNull(device.VpnService?.LastClient, "The service connected after the disconnect.");

        // the person's next connect connects
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    // the connect the disconnect ended: a cancel, or done
    private static async Task IgnoreCancel(Task connect)
    {
        try {
            await connect;
        }
        catch (OperationCanceledException) {
            // the disconnect ended it
        }
    }
}
