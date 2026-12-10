using System.Net;
using System.Text.Json.Nodes;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// The kill switch as the app and its VPN service run it (IVpnKillSwitch), the OS's block played in memory:
// up before a connect's adapter, pointed at each adapter start, kept through an error stop, lifted by a
// person's disconnect, the switch turned off or another app's take of the tunnel, and fail-closed; kept while
// disconnected in lockdown.
[TestClass]
public class KillSwitchTest : TestAppBase
{
    [TestMethod]
    public async Task A_connect_blocks_and_a_persons_disconnect_lifts_it()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var serverIp = token.ServerToken.HostEndPoints?.First().Address ??
                       throw new InvalidOperationException("The token has no server address.");
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect);
        SetIpViaDevice(app, serverIp, isExcluded: false);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.IsTrue(killSwitch.IsUp);

        // the adapter's start points it at the session: what its routes leave out passes, but for the
        // server's address, which only the service reaches while the person's device list takes it
        await AssertEqualsWait(true, () => killSwitch.BlockCount >= 2);
        var rules = killSwitch.Rules ?? throw new InvalidOperationException("The block is not up.");
        Assert.IsFalse(rules.PassIpRanges.Contains(serverIp));

        await app.Disconnect();
        Assert.IsFalse(killSwitch.IsUp);
    }

    // The server's own address, excluded by device, passes as any address excluded so: SSH to the box that runs the
    // server, with the block up.
    [TestMethod]
    public async Task The_servers_address_excluded_by_device_passes_the_block()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var serverIp = token.ServerToken.HostEndPoints?.First().Address ??
                       throw new InvalidOperationException("The token has no server address.");
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect);
        SetIpViaDevice(app, serverIp, isExcluded: true);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        await AssertEqualsWait(true, () => killSwitch.BlockCount >= 2);
        var rules = killSwitch.Rules ?? throw new InvalidOperationException("The block is not up.");
        Assert.IsTrue(rules.PassIpRanges.Contains(serverIp));
    }

    // An end that is no person's disconnect - here an adapter that stopped on its own - leaves the block up,
    // with no session, until a person disconnects.
    [TestMethod]
    public async Task An_error_stop_keeps_the_block_until_a_person_disconnects()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        var adapter = new BreakableVpnAdapter();
        await using var app = CreateApp(CreateDevice(killSwitch, adapter: adapter), KillSwitchMode.UntilDisconnect);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        adapter.Break();
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsNotNull(app.State.LastError);
        Assert.IsTrue(killSwitch.IsUp);
        await AssertEqualsWait(true, () => app.State.IsKillSwitchBlocking);

        await app.Disconnect();
        Assert.IsFalse(killSwitch.IsUp);
        Assert.IsFalse(app.State.IsKillSwitchBlocking);
    }

    // Lockdown: a person's disconnect leaves the block up, by the settings' split with no session, and the level
    // below lifts it.
    [TestMethod]
    public async Task Lockdown_keeps_the_block_after_a_persons_disconnect()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.Lockdown);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        var sessionRules = killSwitch.Rules;

        // put up again by the settings' split, as no session's
        await app.Disconnect();
        Assert.IsTrue(killSwitch.IsUp);
        Assert.AreNotSame(sessionRules, killSwitch.Rules);
        Assert.IsTrue(app.State.IsKillSwitchBlocking);

        app.UserSettings.KillSwitch = KillSwitchMode.UntilDisconnect;
        app.SettingsService.Save();
        await AssertEqualsWait(false, () => killSwitch.IsUp);
        await AssertEqualsWait(false, () => app.State.IsKillSwitchBlocking);
    }

    // A disconnect runs its two parts whatever the other did: an unblock the system refuses comes out, after the VPN's
    // stop, as a block that stays leaves the person offline, which a log line alone would not tell them.
    [TestMethod]
    public async Task An_unblock_the_system_refuses_fails_the_disconnect_after_its_stop()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        killSwitch.UnblockException = new UnauthorizedAccessException("The firewall refused the change.");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => app.Disconnect());
        await app.WaitForState(AppConnectionState.None, TestCt);
        killSwitch.UnblockException = null;
    }

    // A UI in the app's own process changed the settings object the app holds, and a run's first save judged the
    // change against that same object: the switch turned off kept the lockdown's block up.
    [TestMethod]
    public async Task Lockdown_turned_off_at_a_runs_first_save_lifts_the_block()
    {
        var killSwitch = new TestVpnKillSwitch();
        var appOptions = TestAppHelper.CreateAppOptions();
        await using (var firstRun = TestAppHelper.CreateClientApp(appOptions, CreateDevice(killSwitch))) {
            firstRun.UserSettings.KillSwitch = KillSwitchMode.Lockdown;
            firstRun.SettingsService.Save();
            await AssertEqualsWait(true, () => killSwitch.IsUp);
        }

        await using var app = TestAppHelper.CreateClientApp(
            TestAppHelper.CreateAppOptions(storagePath: appOptions.StorageFolderPath), CreateDevice(killSwitch));
        await AssertEqualsWait(true, () => killSwitch.IsUp, "the lockdown's block at the start");

        var settings = (await app.Api.App.GetInfo(TestCt)).UserSettings;
        settings.KillSwitch = KillSwitchMode.Off;
        await app.Api.App.SetUserSettings(settings, TestCt);
        await AssertEqualsWait(false, () => killSwitch.IsUp);
    }

    // Lockdown chosen with no session: the block goes up at once; the switch turned off lifts it.
    [TestMethod]
    public async Task Lockdown_chosen_while_disconnected_blocks_at_once()
    {
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect);
        Assert.IsFalse(killSwitch.IsUp);

        app.UserSettings.KillSwitch = KillSwitchMode.Lockdown;
        app.SettingsService.Save();
        await AssertEqualsWait(true, () => killSwitch.IsUp);
        await AssertEqualsWait(true, () => app.State.IsKillSwitchBlocking);

        app.UserSettings.KillSwitch = KillSwitchMode.Off;
        app.SettingsService.Save();
        await AssertEqualsWait(false, () => killSwitch.IsUp);
        await AssertEqualsWait(false, () => app.State.IsKillSwitchBlocking);
    }

    [TestMethod]
    public async Task The_switch_turned_off_lifts_a_block_an_error_stop_left()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        var adapter = new BreakableVpnAdapter();
        await using var app = CreateApp(CreateDevice(killSwitch, adapter: adapter), KillSwitchMode.UntilDisconnect);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        adapter.Break();
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsTrue(killSwitch.IsUp);

        app.UserSettings.KillSwitch = KillSwitchMode.Off;
        app.SettingsService.Save();
        await AssertEqualsWait(false, () => killSwitch.IsUp);
    }

    // Another app's take of the tunnel is a disconnect too: this app's block goes at once, where the taker's
    // connect would replace or lift it a moment later - here never, as the stand-in taker connects nothing - and
    // the app does not say it blocks.
    [TestMethod]
    public async Task Another_apps_take_of_the_tunnel_lifts_the_block_as_a_disconnect_does()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        var tunnelLock = new TestVpnTunnelLock();
        await using var app = CreateApp(CreateDevice(killSwitch, tunnelLock), KillSwitchMode.UntilDisconnect);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        using var otherHold = await tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt);
        await app.WaitForState(AppConnectionState.None, TestCt);
        await AssertEqualsWait(false, () => killSwitch.IsUp);
        Assert.IsFalse(app.State.IsKillSwitchBlocking);
    }

    // Kept while disconnected, the block is left for the app that took the tunnel, whose connect replaces it with
    // no gap between the two blocks; the app does not say it blocks, as the taker's block is no longer its own.
    [TestMethod]
    public async Task Lockdown_leaves_the_block_to_the_app_that_took_the_tunnel()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        var tunnelLock = new TestVpnTunnelLock();
        await using var app = CreateApp(CreateDevice(killSwitch, tunnelLock), KillSwitchMode.Lockdown);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        using var otherHold = await tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt);
        await app.WaitForState(AppConnectionState.None, TestCt);
        await AssertEqualsWait(false, () => app.State.IsKillSwitchBlocking);
        Assert.IsTrue(killSwitch.IsUp);
    }

    // The switch applies to a session at once, through its reconfigure: on puts the block up, off takes it
    // down, and a later adapter start does not put it back.
    [TestMethod]
    public async Task The_switch_applies_to_a_session_at_once()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.Off);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.IsFalse(killSwitch.IsUp);

        app.UserSettings.KillSwitch = KillSwitchMode.UntilDisconnect;
        app.SettingsService.Save();
        await AssertEqualsWait(true, () => killSwitch.IsUp);

        app.UserSettings.KillSwitch = KillSwitchMode.Off;
        app.SettingsService.Save();
        await AssertEqualsWait(false, () => killSwitch.IsUp);
    }

    // Fail-closed: a block that cannot go up fails the connect, before any adapter comes up.
    [TestMethod]
    public async Task A_block_that_cannot_go_up_fails_the_connect()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch {
            BlockException = new UnauthorizedAccessException("The firewall refused the block.")
        };
        var device = CreateDevice(killSwitch);
        await using var app = CreateApp(device, KillSwitchMode.UntilDisconnect);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the state settles a moment after the connect's failure, later under load
        await Assert.ThrowsAsync<Exception>(() => app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));
        await app.WaitForState(AppConnectionState.None, TestCt);
        Assert.IsNotNull(app.State.LastError);
        Assert.IsNull(device.VpnService?.CurrentVpnAdapter);
    }

    // A change of the switch counted as made before the block took it, so the retry of one the OS refused was taken
    // for done, and the block never went up. It is made again
    [TestMethod]
    public async Task A_switch_turned_on_that_the_os_refused_goes_up_at_its_retry()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.Off);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the OS refuses the block once
        killSwitch.BlockException = new UnauthorizedAccessException("The firewall refused the block.");
        app.UserSettings.KillSwitch = KillSwitchMode.UntilDisconnect;
        app.SettingsService.Save();
        await AssertEqualsWait(1, () => killSwitch.BlockCallCount);
        Assert.IsFalse(killSwitch.IsUp);

        killSwitch.BlockException = null;
        app.SettingsService.Save();
        await AssertEqualsWait(true, () => killSwitch.IsUp);
        Assert.AreEqual(2, killSwitch.BlockCallCount, "The block went up at another ask than the retry.");
    }

    // The block is the tunnel's holder's: a connect without the switch removes another app's, which would
    // block this one's traffic, while this app's person's disconnect leaves it alone.
    [TestMethod]
    public async Task Another_apps_block_goes_only_with_the_tunnel()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch { IsOtherAppBlocking = true };
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.Off);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Disconnect();
        Assert.IsTrue(killSwitch.IsOtherAppBlocking);

        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.IsFalse(killSwitch.IsUp);
    }

    // Where the switch is a premium feature (CONNECT), a free plan connects without the block.
    [TestMethod]
    public async Task A_free_plan_connects_without_the_block_where_it_is_premium()
    {
        // no token from the server, whose own is no public one and would make the profile premium
        var accessManagerOptions = TestHelper.CreateFileAccessManagerOptions();
        accessManagerOptions.ReplyAccessKey = false;
        using var accessManager = await TestHelper.CreateAccessManager(accessManagerOptions);
        await using var server = await TestHelper.CreateServer(accessManager);
        var token = await TestHelper.CreateAccessToken(server);
        token.IsPublic = true; // a CONNECT-style profile: premium comes from a code alone
        var killSwitch = new TestVpnKillSwitch();
        var premium = new AppPremiumOptions { Features = [AppFeature.KillSwitch], AllowImportAccessCode = true };
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect, premium);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);
        Assert.IsFalse(killSwitch.IsUp);
    }

    // A null-capture makes no adapter whose traffic the block could let through, so the switch refuses it.
    [TestMethod]
    public async Task A_null_capture_is_refused_with_the_switch_on()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        await using var app = CreateApp(CreateDevice(killSwitch), KillSwitchMode.UntilDisconnect);
        app.UserSettings.DebugData1 = DebugCommands.NullCapture;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        await Assert.ThrowsAsync<Exception>(() => app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt));
        Assert.IsFalse(killSwitch.IsUp);
    }

    // Migration (added 2026-11-04): remove with KillSwitchSettingsMigration.
    // 9.0.863 saved two switches where the level is now: its file loads with every setting it holds.
    [TestMethod]
    [DataRow(false, true, KillSwitchMode.Off)]
    [DataRow(true, false, KillSwitchMode.UntilDisconnect)]
    [DataRow(true, true, KillSwitchMode.Lockdown)]
    public async Task Load_settings_saved_with_the_two_kill_switch_switches(bool isOn, bool isLockdown,
        KillSwitchMode expected)
    {
        await using var app1 = TestAppHelper.CreateClientApp();
        app1.UserSettings.DropUdp = true;
        app1.SettingsService.Save();
        await app1.DisposeAsync();

        // the file as 9.0.863 wrote it
        var filePath = Path.Combine(app1.StorageFolderPath, "settings.json");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(filePath, TestCt)) ?? throw new InvalidDataException("No settings.");
        var userSettings = root["UserSettings"]?.AsObject() ?? throw new InvalidDataException("No user settings.");
        userSettings["KillSwitch"] = isOn;
        userSettings["KillSwitchLockdown"] = isLockdown;
        await File.WriteAllTextAsync(filePath, root.ToJsonString(), TestCt);

        var appOptions = TestAppHelper.CreateAppOptions(storagePath: app1.StorageFolderPath);
        await using var app2 = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.AreEqual(expected, app2.UserSettings.KillSwitch);
        Assert.IsTrue(app2.UserSettings.DropUdp);
    }

    // Another app's take of the tunnel waits for a change of this app's block under way: let go before it ends, the
    // change would land after the taker's own block.
    [TestMethod]
    public async Task Another_apps_take_waits_for_a_block_change_under_way()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        var killSwitch = new TestVpnKillSwitch();
        var tunnelLock = new TestVpnTunnelLock();
        await using var app = CreateApp(CreateDevice(killSwitch, tunnelLock), KillSwitchMode.Off);
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        // the switch turned on, its block held as it goes up
        var blockGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        killSwitch.BlockGate = blockGate.Task;
        app.UserSettings.KillSwitch = KillSwitchMode.UntilDisconnect;
        app.SettingsService.Save();
        await killSwitch.BlockWaiting.WaitAsync(TimeSpan.FromSeconds(10), TestCt);

        // the ask comes on the taker's own thread, which the revoke holds
        var otherTake = Task.Run(() => tunnelLock.Take(new RecordingVpnTunnelHolder(), TestCt), TestCt);
        await tunnelLock.Asked.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        await Task.Delay(TimeSpan.FromSeconds(1), TestCt);
        Assert.IsFalse(otherTake.IsCompleted, "The tunnel must not change hands while a change of the block is under way.");

        blockGate.SetResult();
        using var otherHold = await otherTake.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
    }

    // a desktop's device, which has a kill switch
    private TestDevice CreateDevice(TestVpnKillSwitch killSwitch, TestVpnTunnelLock? tunnelLock = null,
        IVpnAdapter? adapter = null)
    {
        return new TestDevice(TestAppHelper, _ => adapter ?? new TestNullVpnAdapter()) {
            KillSwitch = killSwitch,
            TunnelLock = tunnelLock
        };
    }

    // the test's device list with the server's address taken into the tunnel, or excluded as a person would
    private void SetIpViaDevice(VpnHoodApp app, IPAddress serverIp, bool isExcluded)
    {
        app.SettingsService.SplitIpViaDeviceSettings.Set(new SplitIpsViaDevice {
            Includes = TestAppHelper.TestIps.AllRemoteTestIps.ToOrderedIpRanges().Union(serverIp).ToText(),
            Excludes = isExcluded ? new IpRange(serverIp).ToString() : ""
        });
    }

    private VpnHoodApp CreateApp(TestDevice device, KillSwitchMode killSwitch, AppPremiumOptions? premium = null)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        if (premium != null)
            appOptions.Premium = premium;

        var app = TestAppHelper.CreateClientApp(appOptions, device);
        app.UserSettings.KillSwitch = killSwitch;
        app.SettingsService.Save();
        return app;
    }
}
