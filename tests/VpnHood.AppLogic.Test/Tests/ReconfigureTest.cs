using System.Net;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.AppLogic.App;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Test;
using WatsonWebserver.Core;
using WatsonWebserver.Lite;

namespace VpnHood.AppLogic.Test.Tests;

// The settings a session takes live reach it whenever they are sent, its making included.
[TestClass]
public class ReconfigureTest : TestAppBase
{
    [TestMethod]
    public async Task A_setting_changed_while_the_app_connects_reaches_the_session()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // the connect held at its diagnose's web check: it has read the settings, and has not handed them to
        // the service yet. The check wants a page of 100 characters at least
        var checkAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkEndPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var webServer = new WebserverLite(
            new WebserverSettings(checkEndPoint.Address.ToString(), checkEndPoint.Port), async ctx => {
                checkAsked.TrySetResult();
                await checkRelease.Task;
                await ctx.Response.Send(new string('-', 100), TestCt);
            });
        _ = webServer.StartAsync(TestCt);
        app.Diagnoser.TestHttpUris = [new Uri($"http://{checkEndPoint}/")];
        app.Diagnoser.HttpTimeout = TimeSpan.FromSeconds(30);

        var dropQuic = !app.UserSettings.DropQuic;
        try {
            var connectTask = app.Connect(vpnProfile.VpnProfileId, diagnose: true, cancellationToken: TestCt);
            await checkAsked.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);

            // the start then writes the settings it read over this one. Dropping QUIC is the setting to watch:
            // the test server carries TCP only by forwarding, which drops it
            app.UserSettings.DropQuic = dropQuic;
            await app.ReconfigureVpnService(TestCt);
            checkRelease.TrySetResult();
            await connectTask;
        }
        finally {
            checkRelease.TrySetResult();
            webServer.TryStop();
        }

        await AssertEqualsWait(dropQuic, () => app.State.SessionStatus?.IsDropQuic, "the session's QUIC drop");
    }

    // An older connect, which the newer one cancelled, reads the settings on its way out after the change: the change
    // is still the newer connect's to send
    [TestMethod]
    public async Task A_setting_changed_while_the_app_connects_reaches_the_session_whatever_an_older_connect_does()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // chosen before, as a connect that chooses its profile saves the settings, which reconfigures; one at a time,
        // so this one comes after those the import and the save set off
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.SettingsService.Save();
        await app.ReconfigureVpnService(TestCt);

        // the newer connect, held at its diagnose's web check: it has read the settings, and has not handed them to the
        // service yet. The check wants a page of 100 characters at least
        var checkAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkEndPoint = TestWebServerLocalEps.AllocateFreeTcpEndPoint(IPAddress.Loopback);
        var webServer = new WebserverLite(
            new WebserverSettings(checkEndPoint.Address.ToString(), checkEndPoint.Port), async ctx => {
                checkAsked.TrySetResult();
                await checkRelease.Task;
                await ctx.Response.Send(new string('-', 100), TestCt);
            });
        _ = webServer.StartAsync(TestCt);
        app.Diagnoser.TestHttpUris = [new Uri($"http://{checkEndPoint}/")];
        app.Diagnoser.HttpTimeout = TimeSpan.FromSeconds(30);

        // the older connect, held as it asks its window whether it is in front, before it reads the settings
        var olderWindow = new HeldUiContext();
        var olderConnect = app.Connect(olderWindow, new ConnectOptions { VpnProfileId = vpnProfile.VpnProfileId },
            TestCt);

        var dropQuic = !app.UserSettings.DropQuic;
        try {
            await olderWindow.Asked.WaitAsync(TimeSpan.FromSeconds(30), TestCt);
            var newerConnect = app.Connect(vpnProfile.VpnProfileId, diagnose: true, cancellationToken: TestCt);
            await checkAsked.Task.WaitAsync(TimeSpan.FromSeconds(30), TestCt);

            // the start then writes the settings it read over this one. Dropping QUIC is the setting to watch: the test
            // server carries TCP only by forwarding, which drops it
            app.UserSettings.DropQuic = dropQuic;
            await app.ReconfigureVpnService(TestCt);

            // the older connect reads the settings now, and ends for the newer one's cancel
            olderWindow.Release();
            await Assert.ThrowsAsync<OperationCanceledException>(() => olderConnect);

            checkRelease.TrySetResult();
            await newerConnect;
        }
        finally {
            olderWindow.Release();
            checkRelease.TrySetResult();
            webServer.TryStop();
        }

        await AssertEqualsWait(dropQuic, () => app.State.SessionStatus?.IsDropQuic, "the session's QUIC drop");
    }

    // A reconfigure rebuilds the split filters with no session too, as a profile change makes one: an idle app read
    // as initializing meanwhile, which hid its last error, as a refused connect's, and made a connect disconnect first
    [TestMethod]
    public async Task An_idle_app_stays_idle_while_a_reconfigure_rebuilds_its_split_filters()
    {
        await using var app = TestAppHelper.CreateClientApp();

        // the state as the rebuild starts: the service tells it right after it turns busy, as it tells the app
        var splitDbPublisher = app.AppServices.SplitDbPublisherService;
        var statesWhileBusy = new List<AppConnectionState>();
        splitDbPublisher.StateChanged += (_, _) => {
            if (splitDbPublisher.IsBusy)
                statesWhileBusy.Add(app.State.ConnectionState);
        };

        await app.ReconfigureVpnService(TestCt);
        Assert.IsNotEmpty(statesWhileBusy, "The reconfigure should have rebuilt a split filter.");
        Assert.IsTrue(statesWhileBusy.All(x => x == AppConnectionState.None),
            $"States while the rebuild ran: {string.Join(", ", statesWhileBusy)}");
    }

    // a window whose answer to whether it is in front waits for the test, as a connect asks it before the settings
    private sealed class HeldUiContext : IUiContext
    {
        private readonly TaskCompletionSource _asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Asked => _asked.Task;
        public void Release() => _release.TrySetResult();

        public async Task<bool> IsActive()
        {
            _asked.TrySetResult();
            await _release.Task;
            return true;
        }

        public Task<bool> IsDestroyed() => Task.FromResult(false);
    }
}
