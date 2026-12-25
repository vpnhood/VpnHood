using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppLogic.Test;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;
using VpnHood.Test;
using VpnHood.Test.Device;

namespace VpnHood.AppUi.Test.Tests;

// A person's disconnect stops Always On until they connect or the device boots, while its switch stays on: the home and
// the settings said nothing of it, and still read On
[TestClass]
public class AlwaysOnPausedTest : UiTestBase
{
    [TestMethod]
    public Task A_disconnect_that_paused_it_is_told_until_the_next_connect()
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) { IsAlwaysOnSupported = true };
            var app = CreateApp(device: device);
            var token = await TestHelper.CreateAccessToken(server);
            var vpnProfileId = app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
            app.UserSettings.AlwaysOn = true;

            // in a session, and after the person's own disconnect
            var view = await StartUi();
            await app.Connect(vpnProfileId, TestCt);
            await AssertTold(view, isPaused: false, Strings.Current.On);
            await app.Disconnect();
            await AssertTold(view, isPaused: true, Strings.Current.AlwaysOnPaused);

            await app.Connect(vpnProfileId, TestCt);
            await AssertTold(view, isPaused: false, Strings.Current.On);
        });
    }

    private async Task AssertTold(MainView view, bool isPaused, string status)
    {
        await view.ViewModel.ReloadInfo(TestCt);
        Settle();
        var texts = view.GetVisualDescendants().OfType<TextBlock>().Where(x => x.IsEffectivelyVisible).Select(x => x.Text).ToArray();
        Assert.AreEqual(isPaused, texts.Contains(Strings.Current.AlwaysOnPausedMsg));

        view.Navigate(new SettingsView(view));
        Settle();
        var item = view.GetVisualDescendants().OfType<SettingsItem>().Single(x => x.Name == "AlwaysOnItem");
        Assert.Contains(status, item.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text));
        view.GoBack();
        Settle();
    }
}
