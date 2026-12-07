using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Test.Tests;

// The protocols page reloads with the app's state, and a focus the reload takes away lands on the page again.
[TestClass]
public class ProtocolsViewTest : UiTestBase
{
    // a reload that hid the row a TV remote's focus was on, as Cloak Mode turned off from a paired browser hides the
    // blocks, left no focus until the next move (finding 352)
    [TestMethod]
    public Task A_reload_that_hides_the_focused_row_lands_the_focus_on_the_page()
    {
        return RunUi(async () => {
            var app = CreateApp();
            var host = await StartUi();
            var page = new ProtocolsView(host);
            host.Navigate(page);
            Settle();

            // on the QUIC block, which Cloak Mode shows
            var blockQuic = FindButton(page, "DropQuicItem");
            blockQuic.Focus(NavigationMethod.Directional);
            Assert.IsTrue(blockQuic.IsFocused);

            // Cloak Mode turned off elsewhere, which hides the blocks
            app.UserSettings.UseTcpForwarding = false;
            app.SettingsService.Save();
            await VhApp.ReloadState(TestCt);
            Settle();

            Assert.IsFalse(blockQuic.IsEffectivelyVisible);
            Assert.AreSame(FindButton(page, "TcpForwardingItem"),
                TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement());
        });
    }

    // the same where the reload disables the row, as a block on UDP holds the QUIC block's switch on
    [TestMethod]
    public Task A_reload_that_disables_the_focused_row_lands_the_focus_on_the_page()
    {
        return RunUi(async () => {
            var app = CreateApp();
            var host = await StartUi();
            var page = new ProtocolsView(host);
            host.Navigate(page);
            Settle();

            var blockQuic = FindButton(page, "DropQuicItem");
            blockQuic.Focus(NavigationMethod.Directional);
            Assert.IsTrue(blockQuic.IsFocused);

            // UDP blocked elsewhere, which holds the QUIC block on
            app.UserSettings.DropUdp = true;
            app.SettingsService.Save();
            await VhApp.ReloadState(TestCt);
            Settle();

            Assert.IsTrue(blockQuic.IsEffectivelyVisible);
            Assert.IsFalse(blockQuic.IsEffectivelyEnabled);
            Assert.AreSame(FindButton(page, "TcpForwardingItem"),
                TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement());
        });
    }

    private static Button FindButton(Control page, string rowName)
    {
        return page.FindControl<Control>(rowName)?.FindFirstButton() ??
               throw new InvalidOperationException($"The page has no button on {rowName}.");
    }
}
