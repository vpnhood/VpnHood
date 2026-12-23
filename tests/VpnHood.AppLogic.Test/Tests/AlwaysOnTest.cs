using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.AlwaysOn;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.ConnectorServices;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Linux;
using VpnHood.Core.Client.Devices.WindowsTun;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Test;
using VpnHood.Test.AccessManagers;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// Always on where the app keeps it itself, as a desktop's service: it connects as the app starts, tries a
// failure to reach a working server again after a pause that grows, and stops for anything else and for a
// person's disconnect; that disconnect stands across the service's restarts until a boot, and a revoke across a boot
// too, until a person connects.
[TestClass]
public class AlwaysOnTest : TestAppBase
{
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(300);

    [TestMethod]
    public async Task The_start_connects_when_on_and_turning_it_on_connects_nothing()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: false);

        // off: the start connects nothing, and turning the switch on connects nothing either
        await using (var app = CreateApp(storagePath)) {
            Assert.AreEqual(AlwaysOnSupport.App, app.Descriptor.AlwaysOnSupport);
            Assert.AreEqual(AlwaysOnStatus.Off, app.State.AlwaysOnState?.Status);
            await Task.Delay(TimeSpan.FromSeconds(1), TestCt); // the app's start, a task of its own, has looked
            app.UserSettings.AlwaysOn = true;
            app.SettingsService.Save();
            await Task.Delay(TimeSpan.FromSeconds(1), TestCt);
            Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
            Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
        }

        // on: the next start connects
        await using var app2 = CreateApp(storagePath);
        await app2.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(AlwaysOnStatus.On, app2.State.AlwaysOnState?.Status);
    }

    [TestMethod]
    public async Task Maintenance_is_tried_again_after_a_pause_that_grows()
    {
        var accessManager = TestHttpAccessManager.Create(await TestHelper.CreateAccessManager());
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);

        // down for maintenance: tried again after the first pause, then after the longer second
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await using var app = CreateApp(storagePath, retryPauses: [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)]);
        var first = await WaitForRetry(app, previousRetryTime: null);
        Assert.AreEqual(nameof(MaintenanceException), first.Error?.TypeName);
        Assert.IsTrue(first.RetryTime <= DateTime.UtcNow + TimeSpan.FromSeconds(1), "The first pause is the shortest.");
        var second = await WaitForRetry(app, first.RetryTime);
        Assert.IsTrue(second.RetryTime >= DateTime.UtcNow + TimeSpan.FromSeconds(2), "The second pause is longer.");

        // back: the next try connects
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 15000);
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
    }

    // With traffic over a capturing adapter (WinDivert, an administrator's), as an idle client never finds the
    // server gone.
    [TestMethod]
    public async Task A_server_out_of_reach_is_tried_again_and_a_session_that_held_starts_the_pauses_over()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        var token = await TestHelper.CreateAccessToken(accessManager);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);

        // no server yet: a failure, so that the next pause would be the long one
        await using var app = CreateApp(storagePath, capture: true,
            retryPauses: [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30)],
            retryPausesResetTime: TimeSpan.FromSeconds(1));
        var first = await WaitForRetry(app, previousRetryTime: null);
        Assert.AreEqual(nameof(UnreachableServerException), first.Error?.TypeName);
        await using var server = await TestHelper.CreateServer(accessManager);
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 10000);

        // the session holds past the reset time, then the server goes and the network ends the session (the
        // transport's SessionTimeout): tried again, after the short pause
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestCt);
        // ReSharper disable once DisposeOnUsingVariable
        await server.DisposeAsync();
        var retry = await WaitForRetry(app, previousRetryTime: null,
            whileWaiting: () => TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100)));
        Assert.IsTrue(retry.RetryTime <= DateTime.UtcNow + TimeSpan.FromSeconds(1),
            $"A held session starts the pauses over. Error: {retry.Error?.TypeName}");
    }

    [TestMethod]
    public async Task A_refusal_stops_it()
    {
        var fileAccessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        fileAccessManagerOptions.SessionOptions.MinClientProtocolVersion = 1000; // a version the server no longer takes
        await using var server = await TestHelper.CreateServer(fileAccessManagerOptions);
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);

        await using var app = CreateApp(storagePath);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        // The minimum is checked before authentication, so the refusal is the ordinary HTTP 401,
        // with no binary session error revealing why this server rejected the request.
        Assert.AreEqual(nameof(RequestAuthorizationException), app.State.AlwaysOnState?.Error?.TypeName);
        Assert.IsNull(app.State.AlwaysOnState?.Error?.Data.GetValueOrDefault("ErrorCode"));

        // and stays so: nothing tries again after the pause
        await Task.Delay(Pause * 3, TestCt);
        Assert.AreEqual(AlwaysOnStatus.Stopped, app.State.AlwaysOnState?.Status);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
    }

    [TestMethod]
    public async Task A_persons_disconnect_stops_it_until_a_persons_connect()
    {
        var accessManager = TestHttpAccessManager.Create(await TestHelper.CreateAccessManager());
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);

        // a disconnect while always on waits to try again
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = HttpStatusCode.ServiceUnavailable;
        await using var app = CreateApp(storagePath, retryPauses: [TimeSpan.FromSeconds(1)]);
        await WaitForRetry(app, previousRetryTime: null);
        await app.Disconnect();
        Assert.AreEqual(AlwaysOnStatus.Stopped, app.State.AlwaysOnState?.Status);
        Assert.IsNull(app.State.AlwaysOnState?.Error);

        // the server is back, and nothing tries it
        accessManager.HttpAccessManagerServer.HttpExceptionStatusCode = null;
        await Task.Delay(TimeSpan.FromSeconds(2), TestCt);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);

        // a person's connect starts it again, and a disconnect of a session stops it again
        await app.Connect(vpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
        await app.Disconnect();
        await app.WaitForState(AppConnectionState.None, TestCt);
        await Task.Delay(Pause * 3, TestCt);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
        Assert.AreEqual(AlwaysOnStatus.Stopped, app.State.AlwaysOnState?.Status);
    }

    // An update installs once the VPN is disconnected, and restarts the service, whose start connected the VPN again
    [TestMethod]
    public async Task A_persons_disconnect_stands_across_a_restart_until_a_persons_connect_or_a_boot()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);

        await using var app = CreateApp(storagePath, device: CreateDevice(bootId: "boot1"));
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Disconnect();
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();

        // the service's restart connects nothing, as before it
        await using var app2 = CreateApp(storagePath, device: CreateDevice(bootId: "boot1"));
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app2.State.AlwaysOnState?.Status);
        Assert.IsNull(app2.State.AlwaysOnState?.Error);
        await Task.Delay(TimeSpan.FromSeconds(1), TestCt);
        Assert.AreEqual(AppConnectionState.None, app2.State.ConnectionState);

        // a person's connect ends it, so the next restart connects
        await app2.Connect(vpnProfileId, cancellationToken: TestCt);
        await app2.WaitForState(AppConnectionState.Connected, TestCt);
        // ReSharper disable once DisposeOnUsingVariable
        await app2.DisposeAsync();
        await using var app3 = CreateApp(storagePath, device: CreateDevice(bootId: "boot1"));
        await app3.WaitForState(AppConnectionState.Connected, TestCt);

        // a disconnect again, and the device boots: the start connects
        await app3.Disconnect();
        // ReSharper disable once DisposeOnUsingVariable
        await app3.DisposeAsync();
        await using var app4 = CreateApp(storagePath, device: CreateDevice(bootId: "boot2"));
        await app4.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(AlwaysOnStatus.On, app4.State.AlwaysOnState?.Status);
    }

    // The switch turned off and on again asks for always on anew
    [TestMethod]
    public async Task Turning_it_off_ends_a_persons_disconnect()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);

        await using var app = CreateApp(storagePath, device: CreateDevice(bootId: "boot1"));
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Disconnect();
        app.UserSettings.AlwaysOn = false;
        app.SettingsService.Save();
        app.UserSettings.AlwaysOn = true;
        app.SettingsService.Save();
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();

        await using var app2 = CreateApp(storagePath, device: CreateDevice(bootId: "boot1"));
        await app2.WaitForState(AppConnectionState.Connected, TestCt);
    }

    // A connect that waits its turn has nothing yet for a disconnect to cancel, and connected after it
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task A_persons_disconnect_ends_a_connect_that_waits_its_turn(bool isAlwaysOn)
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: false);
        await using var app = CreateApp(storagePath);
        await Task.Delay(TimeSpan.FromSeconds(1), TestCt); // the app's start, a task of its own, has looked
        app.UserSettings.AlwaysOn = true;
        app.SettingsService.Save();

        // the connect waits for the turn, held here as a disconnect under way holds it, and the disconnect comes
        var turn = await app.LockConnectionTurn();
        var connect = app.Connect(uiContext: null, new ConnectOptions { IsAlwaysOn = isAlwaysOn }, TestCt);
        var disconnect = app.Disconnect();
        turn.Dispose();
        await Assert.ThrowsExactlyAsync<UserCanceledException>(() => connect);
        await disconnect;
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
        Assert.AreEqual(AlwaysOnStatus.Stopped, app.State.AlwaysOnState?.Status);

        // a person's connect that comes after a disconnect, which still runs, goes on
        turn = await app.LockConnectionTurn();
        disconnect = app.Disconnect();
        connect = app.Connect(uiContext: null, connectOptions: null, TestCt);
        turn.Dispose();
        await disconnect;
        await connect;
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
    }

    // The boot's ID reads on each desktop, and is not the device object's own
    [TestMethod]
    public void A_desktops_boot_id_is_the_machines()
    {
        using IDevice device = CreateDesktopDevice();
        using IDevice device2 = CreateDesktopDevice();
        Assert.IsNotNull(device.BootId);
        Assert.AreEqual(device.BootId, device2.BootId);
    }

    private IDevice CreateDesktopDevice()
    {
        return OperatingSystem.IsWindows()
            ? new WindowsDevice(TestHelper.WorkingPath, isDebugMode: false)
            : new LinuxDevice(TestHelper.WorkingPath, vpnHostPath: "none");
    }

    [TestMethod]
    public async Task A_revoke_stands_across_a_restart_until_a_persons_connect()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();

        // another app takes the tunnel: always on stops
        await using var app = CreateApp(storagePath, tunnelLock);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        using var otherHold = await tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt);
        await app.WaitForState(AppConnectionState.None, TestCt);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();

        // the restart leaves the tunnel to the other app
        await using var app2 = CreateApp(storagePath, tunnelLock);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app2.State.AlwaysOnState?.Status);
        await Task.Delay(Pause * 3, TestCt);
        Assert.AreEqual(AppConnectionState.None, app2.State.ConnectionState);

        // a person's connect takes it back, and ends the revoke
        await app2.Connect(vpnProfileId, cancellationToken: TestCt);
        await app2.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(AlwaysOnStatus.On, app2.State.AlwaysOnState?.Status);
    }

    // The service stops right after another app took the tunnel, before the app has seen why its session ended.
    [TestMethod]
    public async Task A_revoke_the_app_had_not_seen_yet_stands_across_a_restart()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var otherHolder = new RecordingVpnTunnelHolder();

        await using var app = CreateApp(storagePath, tunnelLock);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        using var otherHold = await tunnelLock.Take(otherHolder, TestCt);
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();

        // the restart leaves the tunnel to the other app
        await using var app2 = CreateApp(storagePath, tunnelLock);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app2.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(VpnServiceRevokedException), app2.State.AlwaysOnState?.Error?.TypeName);
        await Task.Delay(Pause * 3, TestCt);
        Assert.AreEqual(AppConnectionState.None, app2.State.ConnectionState);
        Assert.IsFalse(otherHolder.Asked.IsCompleted, "The other app keeps the tunnel.");
    }

    // The app sorted a session's end at the service's Disconnecting, which shows no connection, so a revoke that came
    // while the end let the tunnel go, which only the end carries, was missed: always on tried again, and took the
    // tunnel back from the other app. The session ends by itself, as the server goes, or by the service's own stop,
    // whose end gave the stop's reason as it was asked, before the revoke
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_revoke_only_the_sessions_end_carries_stands(bool isServiceStop)
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var device = CreateDevice(tunnelLock, capture: true);
        await using var app = CreateApp(storagePath, device: device);

        // a session up, its connect over: the app may show it connected before its connect has ended
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await AssertEqualsWait(false, () => app.IsConnectBegunSince(app.ConnectCount), "The connect has not ended.");

        // the session ends, and its end waits as it lets the tunnel go; the app shows its Disconnecting meanwhile, as
        // no connection
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tunnelLock.HoldDisposeGate = releaseGate.Task;
        try {
            await EndSession(server, device, tunnelLock, isServiceStop);
            await app.WaitForState(AppConnectionState.None, TestCt);

            // another app takes the tunnel meanwhile, its ask done; then the end lets the tunnel go
            var otherHolder = new RecordingVpnTunnelHolder();
            var otherTake = Task.Run(() => tunnelLock.Take(otherHolder, TestCt), TestCt);
            await tunnelLock.SecondHoldDisposeWaiting.WaitAsync(TestCt);
            releaseGate.TrySetResult();
            using var otherHold = await otherTake.WaitAsync(TestCt);

            // always on stops for the revoke, and leaves the tunnel to the other app
            await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
            Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);
            await Task.Delay(Pause * 3, TestCt);
            Assert.IsFalse(otherHolder.Asked.IsCompleted, "Always on took the tunnel back.");
            Assert.AreEqual(1, device.StartVpnServiceCount, "Always on connected again.");
        }
        finally {
            releaseGate.TrySetResult();
        }
    }

    // A session the app showed connected before its connect had ended, as a refresh published it, ended for the
    // server's loss while another app took the tunnel: the connect failed for the loss, which always on tried again,
    // and the revoke that only the end carries, which came for no session it knew, was missed
    [TestMethod]
    public async Task Revoke_between_published_connected_and_connect_completion_wins()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TestDevice(TestAppHelper, _ => new TestVpnAdapter(TestHelper.CreateTestVpnAdapterOptions())) {
            IsAlwaysOnSupported = true,
            TunnelLock = tunnelLock,
            StartVpnServiceHandler = _ => startGate.Task
        };

        // the service connects while the device's start call has not returned: the app shows the session, its
        // connect not over
        await using var app = CreateApp(storagePath, device: device);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            await app.WaitForState(AppConnectionState.Connected, TestCt);
            Assert.IsTrue(app.IsConnectBegunSince(app.ConnectCount), "The connect has ended.");

            // the server goes, and the session's end waits as it lets the tunnel go, the connect still under way; the
            // connect then fails for the loss
            tunnelLock.HoldDisposeGate = releaseGate.Task;
            await EndSession(server, device, tunnelLock, isServiceStop: false);
            await app.WaitForState(AppConnectionState.Connecting, TestCt);
            startGate.TrySetResult();

            // another app takes the tunnel meanwhile, its ask done; then the end lets the tunnel go
            var otherHolder = new RecordingVpnTunnelHolder();
            var otherTake = Task.Run(() => tunnelLock.Take(otherHolder, TestCt), TestCt);
            await tunnelLock.SecondHoldDisposeWaiting.WaitAsync(TestCt);
            releaseGate.TrySetResult();
            using var otherHold = await otherTake.WaitAsync(TestCt);

            // the revoke outranks the connect's own failure: always on stops, and leaves the tunnel to the other app
            await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
            Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);
            await Task.Delay(Pause * 3, TestCt);
            Assert.IsFalse(otherHolder.Asked.IsCompleted, "Always on took the tunnel back.");
            Assert.AreEqual(1, device.StartVpnServiceCount, "Always on connected again.");
        }
        finally {
            releaseGate.TrySetResult();
            startGate.TrySetResult();
        }
    }

    // The app closed while the service's end was still to come, the session its Disconnecting showed as none: the
    // revoke that end carried was never seen, and the next start took the tunnel back from the other app. A close that
    // disconnects joins the end; one that does not leaves it to the next start, which reads the service's last word
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Disposing_during_service_teardown_preserves_the_final_revoke(bool disconnectOnDispose)
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var device = CreateDevice(tunnelLock, capture: true);
        var otherHolder = new RecordingVpnTunnelHolder();
        var app = CreateApp(storagePath, device: device, disconnectOnDispose: disconnectOnDispose);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            await app.WaitForState(AppConnectionState.Connected, TestCt);

            // the server goes, and the session's end waits as it lets the tunnel go; the app shows its Disconnecting,
            // as no connection, and another app takes the tunnel meanwhile, which the end carries
            tunnelLock.HoldDisposeGate = releaseGate.Task;
            await EndSession(server, device, tunnelLock, isServiceStop: false);
            await app.WaitForState(AppConnectionState.None, TestCt);
            var otherTake = Task.Run(() => tunnelLock.Take(otherHolder, TestCt), TestCt);
            await tunnelLock.SecondHoldDisposeWaiting.WaitAsync(TestCt);

            // the app closes as the end goes on
            var dispose = app.DisposeAsync();
            releaseGate.TrySetResult();
            await dispose;
            using var otherHold = await otherTake.WaitAsync(TestCt);
            await AssertEqualsWait(ClientState.Disposed, () => ReadServiceState(device), "The service has not ended.");

            // a close that disconnects joined the end: the revoke it recorded alone stops always on, the service's
            // own word gone
            if (disconnectOnDispose)
                File.Delete(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName));

            // the restart leaves the tunnel to the other app
            await using var app2 = CreateApp(storagePath, tunnelLock);
            await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app2.State.AlwaysOnState?.Status);
            Assert.AreEqual(nameof(VpnServiceRevokedException), app2.State.AlwaysOnState?.Error?.TypeName);
            await Task.Delay(Pause * 3, TestCt);
            Assert.AreEqual(AppConnectionState.None, app2.State.ConnectionState);
            Assert.IsFalse(otherHolder.Asked.IsCompleted, "The restart took the tunnel back.");
        }
        finally {
            releaseGate.TrySetResult();
            await app.DisposeAsync();
        }
    }

    // An app started while the service's teardown before it was still under way: always on connected at once, before
    // that end came, which may carry a revoke, and took the tunnel back from the app that had taken it. Its one
    // decision waits for the manager to resolve that teardown, here by its stop, which waits for the end, and is made
    // from the end's word: a revoke stops always on, an ordinary end connects once. A status the start cannot read is
    // resolved the same way, never taken for none. An end later than the stop's limit is a visible failure, never a
    // wait for good, and the decision lasts through the pause: the retry connected, where the end that came during
    // the pause carried a revoke, and took the tunnel back. The service outlives the app's close, as a service in a
    // process of its own does, so its channel stays up through its teardown. The service's own stop ends the session,
    // with no capture: a server's going is noticed by traffic, whose new connections to the gone server fill the
    // process's connect slots that the other tests' connects wait for
    [TestMethod]
    [DataRow(true, false, false)]
    [DataRow(false, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    [DataRow(true, false, true)]
    public async Task A_start_during_the_service_teardown_decides_at_its_end(bool isRevoked, bool isStatusUnreadable,
        bool isEndLate)
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var device = CreateDevice(tunnelLock, isServiceKept: true);
        var otherHolder = new RecordingVpnTunnelHolder();
        var app = CreateApp(storagePath, device: device, disconnectOnDispose: false);
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try {
            // the connect over, so nothing of it comes after the teardown begins
            await app.WaitForState(AppConnectionState.Connected, TestCt);
            await AssertEqualsWait(false, () => app.IsConnectBegunSince(app.ConnectCount),
                "The connect has not ended.");

            // the service stops, and the session's end waits as it lets the tunnel go; where the end carries a revoke,
            // another app takes the tunnel meanwhile
            tunnelLock.HoldDisposeGate = releaseGate.Task;
            await EndSession(server, device, tunnelLock, isServiceStop: true);
            await app.WaitForState(AppConnectionState.None, TestCt);
            var otherTake = isRevoked ? Task.Run(() => tunnelLock.Take(otherHolder, TestCt), TestCt) : null;
            if (isRevoked)
                await tunnelLock.SecondHoldDisposeWaiting.WaitAsync(TestCt);

            // the app closes, leaving the end to come, and the next starts while it is still under way, the status
            // one it may not read
            await app.DisposeAsync();
            Assert.AreEqual(ClientState.Disconnecting, await ReadServiceState(device));
            var statusFilePath = Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
            if (isStatusUnreadable)
                await File.WriteAllTextAsync(statusFilePath, "{ \"ClientState\":", TestCt);

            var device2 = CreateDevice(tunnelLock);
            await using var app2 = CreateApp(storagePath, device: device2,
                retryPauses: [isEndLate ? TimeSpan.FromSeconds(8) : Pause]);

            // its decision waits for the end, and connects nothing meanwhile
            await AssertEqualsWait(true, () => app2.IsAlwaysOnStartWaiting, "The start did not wait for the end.");
            await Task.Delay(Pause * 3, TestCt);
            Assert.AreEqual(0, app2.ConnectCount, "The start connected before the end came.");
            Assert.IsFalse(otherHolder.Asked.IsCompleted, "The start took the tunnel before the end came.");

            if (isEndLate) {
                // the end has not come by the manager's stop's limit: always on fails visibly and waits its pause, the
                // decision still the start's, and has connected nothing
                await AssertEqualsWait(AlwaysOnStatus.Waiting, () => app2.State.AlwaysOnState?.Status,
                    "The start still waits for the end.", timeout: 30_000);

                Assert.AreEqual(nameof(TimeoutException), app2.State.AlwaysOnState?.Error?.TypeName);
                Assert.IsTrue(app2.IsAlwaysOnStartWaiting, "The start's decision ended at its failure.");
                Assert.AreEqual(0, app2.ConnectCount, "The start connected without the end.");
            }

            // the end comes, during the pause where it came late
            releaseGate.TrySetResult();
            if (otherTake != null) {
                // with the revoke: always on stops there, and the tunnel stays the other app's
                using var otherHold = await otherTake.WaitAsync(TestCt);
                await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app2.State.AlwaysOnState?.Status,
                    "Always on did not stop for the revoke.", timeout: 20_000);

                await AssertEqualsWait(false, () => app2.IsAlwaysOnStartWaiting, "The start's decision did not end.");
                Assert.AreEqual(nameof(VpnServiceRevokedException), app2.State.AlwaysOnState?.Error?.TypeName);
                await Task.Delay(Pause * 3, TestCt);
                Assert.AreEqual(AppConnectionState.None, app2.State.ConnectionState);
                Assert.IsFalse(otherHolder.Asked.IsCompleted, "The start took the tunnel back.");
                Assert.AreEqual(0, app2.ConnectCount, "The start connected.");
                Assert.AreEqual(0, device2.StartVpnServiceCount, "The start started the VPN service.");
                return;
            }

            // An ordinary end: always on connects, once; where the end came late, after the pause, by when the service
            // before has stopped itself, 3 seconds after its end. The two services share the test's one folder here,
            // whose channel file the old one's stop takes away, as no two services of a device ever do
            if (isEndLate) {
                await AssertEqualsWait(true, () => device.VpnService?.IsDisposed != false,
                    "The service before did not stop.", timeout: 10_000);

                Assert.AreEqual(0, app2.ConnectCount, "The start connected before its pause ended.");
            }

            await app2.WaitForState(AppConnectionState.Connected, TestCt, timeout: 20_000);
            await AssertEqualsWait(false, () => app2.IsAlwaysOnStartWaiting, "The start's decision did not end.");
            await Task.Delay(Pause * 3, TestCt);
            Assert.AreEqual(1, device2.StartVpnServiceCount, "The start did not connect once.");
        }
        finally {
            releaseGate.TrySetResult();
            await app.DisposeAsync();
            device.DisposeService();
        }
    }

    // A service that died in its teardown left its Disconnecting in the status file, which never changes: always on's
    // start waited for an end that never came, on and never connected. The manager's stop takes a service whose channel
    // is gone for ended, and the start connects
    [TestMethod]
    public async Task A_start_with_a_dead_disconnecting_service_does_not_wait_forever()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var device = CreateDevice();
        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await TestVpnServiceWords.Write(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
            ClientState.Disconnecting, cancellationToken: TestCt);

        await using var app = CreateApp(storagePath, device: device);
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 20_000);
        Assert.AreEqual(1, device.StartVpnServiceCount);
    }

    // The start's decision looked at whether it was still the start's only after its stop, so one on its way to that
    // stop as a person connected stopped the person's session. The stop takes the app's connect and disconnect turn,
    // and a decision a connect took over stops nothing
    [TestMethod]
    public async Task A_start_decision_a_persons_connect_took_over_stops_nothing()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);
        var device = CreateDevice();
        Directory.CreateDirectory(device.VpnServiceConfigFolder);
        await TestVpnServiceWords.Write(Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
            ClientState.Disconnecting, cancellationToken: TestCt);

        // the start's decision held on its way to its stop, and the person connects meanwhile
        var decisionGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = CreateApp(storagePath, device: device, startDecisionGate: decisionGate.Task);
        try {
            await AssertEqualsWait(true, () => app.IsAlwaysOnStartWaiting, "The start did not decide after the end.");
            await app.Connect(vpnProfileId, cancellationToken: TestCt);
            Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
        }
        finally {
            decisionGate.TrySetResult();
        }

        // the decision goes on, and stops nothing
        await AssertEqualsWait(false, () => app.IsAlwaysOnStartWaiting, "The start's decision did not end.");
        await Task.Delay(Pause * 3, TestCt);
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState,
            "The start's decision stopped the person's session.");

        Assert.AreEqual(1, device.StartVpnServiceCount, "The VPN service was started again.");
    }

    // The service died after its Disconnecting, so its end never comes: always on sorts the session by the
    // Disconnecting once its wait for the end is over, where it would wait for good
    [TestMethod]
    public async Task A_session_whose_end_never_comes_is_sorted_by_its_disconnecting()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var device = CreateDevice(tunnelLock, capture: true);
        await using var app = CreateApp(storagePath, device: device);
        app.ServiceEndTimeout = TimeSpan.FromSeconds(1);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the server goes and the session ends, its end held for good as it lets the tunnel go
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tunnelLock.HoldDisposeGate = releaseGate.Task;
        try {
            await EndSession(server, device, tunnelLock, isServiceStop: false);
            await app.WaitForState(AppConnectionState.None, TestCt);

            // the network's end, tried again
            await AssertEqualsWait(AlwaysOnStatus.Waiting, () => app.State.AlwaysOnState?.Status,
                "Always on still waits for the end.");
        }
        finally {
            releaseGate.TrySetResult();
        }
    }

    // A session sorted by its Disconnecting once the app's wait for its end was over, as its end let the tunnel go
    // slowly: a revoke that came meanwhile, which only that end carries, was missed, and always on, waiting to try
    // again, would take the tunnel back from the other app. The end's revoke still stands
    [TestMethod]
    public async Task A_revoke_the_end_brings_after_the_wait_still_stands()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();
        var device = CreateDevice(tunnelLock, capture: true);
        var retryPause = TimeSpan.FromSeconds(5);
        await using var app = CreateApp(storagePath, device: device, retryPauses: [retryPause]);
        app.ServiceEndTimeout = TimeSpan.FromSeconds(1);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the server goes and the session ends, its end held as it lets the tunnel go, past the app's wait: always on
        // sorts the session by the Disconnecting, the network's end, and waits to try again
        var releaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tunnelLock.HoldDisposeGate = releaseGate.Task;
        try {
            await EndSession(server, device, tunnelLock, isServiceStop: false);
            await AssertEqualsWait(AlwaysOnStatus.Waiting, () => app.State.AlwaysOnState?.Status);

            // another app takes the tunnel meanwhile, its ask done; then the end lets the tunnel go
            var otherHolder = new RecordingVpnTunnelHolder();
            var otherTake = Task.Run(() => tunnelLock.Take(otherHolder, TestCt), TestCt);
            await tunnelLock.SecondHoldDisposeWaiting.WaitAsync(TestCt);
            releaseGate.TrySetResult();
            using var otherHold = await otherTake.WaitAsync(TestCt);

            // always on stops for the revoke, and leaves the tunnel to the other app past the pause it waited
            await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
            Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);
            await Task.Delay(retryPause + TimeSpan.FromSeconds(1), TestCt);
            Assert.IsFalse(otherHolder.Asked.IsCompleted, "Always on took the tunnel back.");
            Assert.AreEqual(1, device.StartVpnServiceCount, "Always on connected again.");
        }
        finally {
            releaseGate.TrySetResult();
        }
    }

    // ends the connected session, by the server's going or by the service's own stop, until its end waits at the
    // tunnel's release
    private async Task EndSession(VpnHoodServer server, TestDevice device, TestVpnTunnelLock tunnelLock,
        bool isServiceStop)
    {
        if (isServiceStop) {
            var vpnService = device.VpnService ??
                             throw new InvalidOperationException("The VPN service is not running.");
            vpnService.OnStop();
        }
        else {
            await server.DisposeAsync();
        }

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!tunnelLock.HoldDisposeWaiting.IsCompleted && DateTime.UtcNow < deadline)
            await TestHelper.Test_Https(throwError: false, timeout: TimeSpan.FromMilliseconds(100));
        Assert.IsTrue(tunnelLock.HoldDisposeWaiting.IsCompleted, "The session did not end.");
    }

    // the VPN service's last word, as its status file has it, or null where it cannot be read now
    private static async Task<ClientState?> ReadServiceState(TestDevice device)
    {
        try {
            await using var stream = new FileStream(
                Path.Combine(device.VpnServiceConfigFolder, ClientOptions.VpnStatusFileName),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            var connectionInfo = await JsonSerializer.DeserializeAsync<ConnectionInfo>(stream);
            return connectionInfo?.ClientState;
        }
        catch (Exception ex) when (ex is IOException or JsonException) {
            return null;
        }
    }

    // A person's connect ends a revoke; one that fails before the VPN service starts leaves the old revoke in the
    // service's last word, and the disconnect that follows must not bring it back.
    [TestMethod]
    public async Task A_revoke_a_persons_connect_ended_stays_ended()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();

        // another app takes the tunnel: always on stops for the revoke
        await using var app = CreateApp(storagePath, tunnelLock);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        using var otherHold = await tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);

        // a person's connect fails before the VPN service starts, and a disconnect follows. The connect always on tries
        // once more for the plan the failed one changed ends with it: the restart below is a new process's, which no
        // write of this app's can meet, where a read of the app's state during a write here would find none
        await Assert.ThrowsAsync<NotExistsException>(() => app.Connect(Guid.NewGuid(), cancellationToken: TestCt));
        await app.Disconnect();
        await AssertEqualsWait(false, () => app.IsConnectBegunSince(app.ConnectCount), "A connect has not ended.");
        // ReSharper disable once DisposeOnUsingVariable
        await app.DisposeAsync();

        // the restart connects
        await using var app2 = CreateApp(storagePath, tunnelLock);
        await app2.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.AreEqual(AlwaysOnStatus.On, app2.State.AlwaysOnState?.Status);
    }

    // Always on chose to connect - a retry fell due, say - and something came before its connect began.
    [TestMethod]
    public async Task Always_ons_connect_gives_way_to_a_persons_disconnect_or_connect_that_came_after_it()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);

        // a person's disconnect: it stays disconnected
        var device = CreateDevice();
        await using var app = CreateApp(storagePath, device: device);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Disconnect();
        await app.Connect(uiContext: null, new ConnectOptions { IsAlwaysOn = true }, TestCt);
        Assert.AreEqual(AppConnectionState.None, app.State.ConnectionState);
        Assert.AreEqual(AlwaysOnStatus.Stopped, app.State.AlwaysOnState?.Status);

        // a person's connect, slow to start: it goes on
        device.StartServiceDelay = TimeSpan.FromSeconds(2);
        var personsConnect = app.Connect(vpnProfileId, cancellationToken: TestCt);
        await AssertEqualsWait(AppConnectionState.Initializing, () => app.State.ConnectionState);
        await app.Connect(uiContext: null, new ConnectOptions { IsAlwaysOn = true }, TestCt);
        await personsConnect;
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
    }

    [TestMethod]
    public async Task A_plan_change_during_a_try_that_stops_makes_it_try_once_more()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        token.IsPublic = true; // a CONNECT-style profile: premium comes from a code alone
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);
        var premium = new AppPremiumOptions { Features = [AppFeature.AlwaysOn], AllowImportAccessCode = true };

        // the start's try, under a free plan, which the VPN service refuses, is slow to reach it, and a code
        // comes meanwhile
        var device = CreateDevice();
        device.StartServiceDelay = TimeSpan.FromSeconds(2);
        await using var app = CreateApp(storagePath, premium: premium, device: device);
        await AssertEqualsWait(AppConnectionState.Initializing, () => app.State.ConnectionState);
        var accessCode = TestAppHelper.BuildAccessCode();
        accessManager.AccessCodes.Add(accessCode, (await TestHelper.CreateAccessToken(server)).TokenId);
        app.VpnProfileService.Update(vpnProfileId, new VpnProfileUpdateParams { AccessCode = accessCode });
        device.StartServiceDelay = TimeSpan.Zero;

        // the free try is refused, and always on tries once more under the code, and connects
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 15000);
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
    }

    [TestMethod]
    public async Task Without_its_plan_it_is_refused_and_a_plan_change_tries_once_more()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        token.IsPublic = true; // a CONNECT-style profile: premium comes from a code alone
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);
        var premium = new AppPremiumOptions { Features = [AppFeature.AlwaysOn], AllowImportAccessCode = true };

        // a free profile: the VPN service refuses always on's connect, which stops it
        await using var app = CreateApp(storagePath, premium: premium);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(PremiumOnlyException), app.State.AlwaysOnState?.Error?.TypeName);

        // a code makes it premium: always on tries once more, and connects
        var accessCode = TestAppHelper.BuildAccessCode();
        accessManager.AccessCodes.Add(accessCode, (await TestHelper.CreateAccessToken(server)).TokenId);
        app.VpnProfileService.Update(vpnProfileId, new VpnProfileUpdateParams { AccessCode = accessCode });
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 10000);

        // the app shows the session up a moment before its connect ends, which always on sorts at that end
        await AssertEqualsWait(AlwaysOnStatus.On, () => app.State.AlwaysOnState?.Status);
    }

    [TestMethod]
    public async Task A_persons_connect_takes_over_from_always_ons_connect_on_its_way()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);

        // always on's start connect waits for a VPN service slow to start, and a person connects meanwhile
        var device = CreateDevice();
        device.StartServiceDelay = TimeSpan.FromSeconds(3);
        await using var app = CreateApp(storagePath, device: device);
        await AssertEqualsWait(AppConnectionState.Initializing, () => app.State.ConnectionState);
        await Task.Delay(TimeSpan.FromMilliseconds(500), TestCt); // the slow start has begun its wait
        device.StartServiceDelay = TimeSpan.Zero;
        await app.Connect(vpnProfileId, cancellationToken: TestCt);

        // the older connect's end, which the person's cancelled, leaves the person's session alone
        await Task.Delay(TimeSpan.FromSeconds(4), TestCt);
        Assert.AreEqual(AppConnectionState.Connected, app.State.ConnectionState);
        Assert.AreEqual(AlwaysOnStatus.On, app.State.AlwaysOnState?.Status);
    }

    [TestMethod]
    public async Task A_diagnose_connects_session_is_sorted_by_how_it_ended()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);
        var tunnelLock = new TestVpnTunnelLock();

        // a person's diagnose connect after the start's
        await using var app = CreateApp(storagePath, tunnelLock);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        await app.Api.App.Diagnose(vpnProfileId, TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // another app takes the tunnel: always on stops for the revoke, not for the diagnose's "no error found"
        using var otherHold = await tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt);
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(VpnServiceRevokedException), app.State.AlwaysOnState?.Error?.TypeName);
    }

    [TestMethod]
    public async Task A_connect_its_caller_gave_up_on_is_tried_again()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, vpnProfileId) = await SaveSettings(token, alwaysOn: true);

        // after the start's connect, a person's, slow to start, whose caller gives up on it, as a window's
        // timed-out request does
        var device = CreateDevice();
        await using var app = CreateApp(storagePath, device: device, retryPauses: [TimeSpan.FromSeconds(1)]);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        device.StartServiceDelay = TimeSpan.FromSeconds(3);
        using var callerCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        callerCts.CancelAfter(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            app.Connect(vpnProfileId, cancellationToken: callerCts.Token));

        // tried again, and connected
        device.StartServiceDelay = TimeSpan.Zero;
        var retry = await WaitForRetry(app, previousRetryTime: null);
        Assert.IsTrue(retry.Error?.TypeName is nameof(OperationCanceledException) or nameof(TaskCanceledException),
            $"Error: {retry.Error?.TypeName}");
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 10000);
    }

    [TestMethod]
    public async Task An_end_with_no_reason_stops_it_as_an_error_does()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);

        // the VPN service ends the session by itself, giving no reason
        var device = CreateDevice();
        await using var app = CreateApp(storagePath, device: device);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        var vpnService = device.VpnService ?? throw new InvalidOperationException("The VPN service is not running.");
        vpnService.OnStop();

        // stopped with a reason, so it reads as no person's disconnect
        await AssertEqualsWait(AlwaysOnStatus.Stopped, () => app.State.AlwaysOnState?.Status);
        Assert.AreEqual(nameof(VpnServiceException), app.State.AlwaysOnState?.Error?.TypeName);
    }

    [TestMethod]
    public async Task An_adapter_that_stopped_on_its_own_is_tried_again()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var (storagePath, _) = await SaveSettings(token, alwaysOn: true);
        var adapters = new List<BreakableVpnAdapter>();
        var device = new TestDevice(TestAppHelper, _ => {
            var adapter = new BreakableVpnAdapter();
            adapters.Add(adapter);
            return adapter;
        }) { IsAlwaysOnSupported = true };

        // the session's adapter breaks, as one whose interface is disabled or gone, and stops itself
        await using var app = CreateApp(storagePath, device: device, retryPauses: [TimeSpan.FromSeconds(1)]);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        adapters.Single().Break();

        // tried again, and the next connect's new adapter connects
        var retry = await WaitForRetry(app, previousRetryTime: null);
        Assert.AreEqual(nameof(VpnAdapterFailedException), retry.Error?.TypeName);
        await app.WaitForState(AppConnectionState.Connected, TestCt, timeout: 10000);
        Assert.HasCount(2, adapters);
    }

    // What the cases above do not reach: the app's own VPN service out of reach, a broken connection or
    // handshake, a connect its caller gave up on, one refused while the app installs its update and a network
    // without the server's IP version are tried again, and so is an access error once the session was up, from a
    // server that lost it; at a connect it is a refused key, as an HTTP 401 is.
    [TestMethod]
    public void What_is_tried_again()
    {
        ApiError[] triedAgain = [
            new VpnServiceUnreachableException("unreachable").ToApiError(),
            new VpnServiceNotReadyException("not ready").ToApiError(),
            new VpnServiceTimeoutException("timeout") { TimeoutDuration = TimeSpan.FromSeconds(30) }.ToApiError(),
            new IOException().ToApiError(),
            new AuthenticationException().ToApiError(),
            new OperationCanceledException().ToApiError(),
            new TaskCanceledException().ToApiError(),
            new AppUpdatingException().ToApiError(),
            new ServerIpVersionUnsupportedException("no IPv6").ToApiError()
        ];
        foreach (var error in triedAgain)
            Assert.IsTrue(AppAlwaysOnService.IsTriedAgain(error, sessionWasUp: false), error.TypeName);

        var accessError = new SessionException(SessionErrorCode.AccessError).ToApiError();
        Assert.IsTrue(AppAlwaysOnService.IsTriedAgain(accessError, sessionWasUp: true));
        Assert.IsFalse(AppAlwaysOnService.IsTriedAgain(accessError, sessionWasUp: false));

        ApiError[] stopping = [
            new UnauthorizedAccessException().ToApiError(),
            new RequestAuthorizationException(DateTimeOffset.UtcNow).ToApiError(),
            new SessionException(SessionErrorCode.SessionSuppressedBy).ToApiError(),
            new InvalidOperationException().ToApiError()
        ];
        foreach (var error in stopping)
            Assert.IsFalse(AppAlwaysOnService.IsTriedAgain(error, sessionWasUp: true), error.TypeName);
    }

    // The app as a desktop's service runs it, with short pauses. Made by Init alone: its always on connects as
    // it starts, while the helper's CreateClientApp would still be writing the settings SaveSettings has saved.
    // startDecisionGate: holds the start's decision on its way to the stop of the teardown it found
    private VpnHoodApp CreateApp(string storagePath, TestVpnTunnelLock? tunnelLock = null,
        AppPremiumOptions? premium = null, IReadOnlyList<TimeSpan>? retryPauses = null,
        TimeSpan? retryPausesResetTime = null, bool capture = false, TestDevice? device = null,
        bool disconnectOnDispose = true, Task? startDecisionGate = null)
    {
        var appOptions = TestAppHelper.CreateAppOptions(storagePath: storagePath);
        appOptions.DisconnectOnDispose = disconnectOnDispose;
        appOptions.AlwaysOnOptions = new AppAlwaysOnOptions {
            RetryPauses = retryPauses ?? [Pause],
            RetryPausesResetTime = retryPausesResetTime ?? TimeSpan.FromMinutes(10),
            StartDecisionGate = startDecisionGate ?? Task.CompletedTask
        };

        if (premium != null)
            appOptions.Premium = premium;

        return VpnHoodApp.Init(device ?? CreateDevice(tunnelLock, capture), appOptions);
    }

    // a desktop's device, which keeps always on itself; isServiceKept: its service outlives the app's close
    private TestDevice CreateDevice(TestVpnTunnelLock? tunnelLock = null, bool capture = false,
        bool isServiceKept = false, string? bootId = null)
    {
        var adapterOptions = TestHelper.CreateTestVpnAdapterOptions();
        return new TestDevice(TestAppHelper,
            _ => capture ? new TestVpnAdapter(adapterOptions) : new TestNullVpnAdapter()) {
            IsAlwaysOnSupported = true,
            TunnelLock = tunnelLock,
            IsServiceKeptOnDispose = isServiceKept,
            BootId = bootId
        };
    }

    // What a person set before the service started: the profile and the switch. The app that saves them
    // keeps no always on itself (the test device's default), so it connects nothing meanwhile.
    private async Task<(string StoragePath, Guid VpnProfileId)> SaveSettings(Token token, bool alwaysOn)
    {
        var storagePath = Path.Combine(TestHelper.WorkingPath, "AppData_" + Guid.CreateVersion7());
        await using var app = TestAppHelper.CreateClientApp(TestAppHelper.CreateAppOptions(storagePath: storagePath));
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.UserSettings.AlwaysOn = alwaysOn;
        app.SettingsService.Save();
        return (storagePath, vpnProfile.VpnProfileId);
    }

    // the next wait after a failure: one whose retry time is not the one given
    private async Task<AlwaysOnState> WaitForRetry(VpnHoodApp app, DateTime? previousRetryTime,
        Func<Task>? whileWaiting = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline) {
            var alwaysOnState = app.State.AlwaysOnState;
            if (alwaysOnState is { Status: AlwaysOnStatus.Waiting } && alwaysOnState.RetryTime != previousRetryTime)
                return alwaysOnState;

            if (whileWaiting != null)
                await whileWaiting();
            await Task.Delay(20, TestCt);
        }

        // What always on was doing as the time ran out, as a failure that comes once in a full run keeps only its
        // message: On with a connection on its way is a connect that never ended, Waiting past its retry time a
        // wait that never ended, and Stopped a failure it did not try again.
        throw new TimeoutException($"Always on did not wait to try again. {Describe(app.State, previousRetryTime)}");
    }

    private static string Describe(AppState state, DateTime? previousRetryTime)
    {
        var alwaysOnState = state.AlwaysOnState;
        return $"At {DateTime.UtcNow:HH:mm:ss.fff} UTC, AlwaysOn: {alwaysOnState?.Status.ToString() ?? "none"}, " +
               $"RetryTime: {Format(alwaysOnState?.RetryTime)}, PreviousRetryTime: {Format(previousRetryTime)}, " +
               $"Error: {Format(alwaysOnState?.Error)}, " +
               $"ConnectionState: {state.ConnectionState}, LastError: {Format(state.LastError)}.";
    }

    private static string Format(DateTime? time)
    {
        return time?.ToString("HH:mm:ss.fff") ?? "none";
    }

    private static string Format(ApiError? error)
    {
        return error == null ? "none" : $"{error.TypeName} (\"{error.Message}\")";
    }
}
