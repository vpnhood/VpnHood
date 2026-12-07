using Avalonia.Controls;
using Avalonia.Input;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Test.Pages;

namespace VpnHood.AppUi.Test.Tests;

// The main view's dialogs: the page beneath keeps no focus while one is open and gets back the one it had, and a
// cancel takes its dialog down wherever it is among them.
[TestClass]
public class DialogTest : UiTestBase
{
    // the focus a dialog found comes back when it closes, and the page's own default takes none meanwhile
    [TestMethod]
    public Task A_dialog_gives_back_the_focus_it_found()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var page = new FocusTestPage();
            host.Navigate(page);
            Settle();
            page.Second.Focus(NavigationMethod.Directional);
            Assert.IsTrue(page.Second.IsFocused);

            var dialog = new ConfirmDialog("Title", "Message");
            var answer = host.ShowDialog(dialog, TestCt);
            Settle();
            Assert.IsTrue(dialog.IsKeyboardFocusWithin, "The dialog did not take the focus.");

            page.FocusDefault();
            Settle();
            Assert.IsTrue(dialog.IsKeyboardFocusWithin, "The page took the focus from the dialog.");

            dialog.Close(true);
            Assert.IsTrue(await answer);
            Settle();
            Assert.AreSame(page.Second, TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement());
        });
    }

    // a token canceled already shows nothing; one canceled from another thread takes its dialog down from under the one
    // above it before its caller hears of the cancel, and the one above stays, with the focus where the person has it,
    // and answers; the page is back once the last has gone
    [TestMethod]
    public Task A_canceled_dialog_goes_and_the_one_above_it_stays()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            using var canceledCts = new CancellationTokenSource();
            await canceledCts.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                host.ShowDialog(new ConfirmDialog("Title", "Message"), canceledCts.Token));
            Assert.IsFalse(host.DialogLayer.IsVisible);

            using var lowerCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
            var lower = new ConfirmDialog("Lower", "Message");
            var upper = new ConfirmDialog("Upper", "Message");
            var lowerAnswer = host.ShowDialog(lower, lowerCts.Token);
            var upperAnswer = host.ShowDialog(upper, TestCt);
            Settle();
            upper.YesButton.Focus(NavigationMethod.Directional);
            Assert.IsTrue(upper.YesButton.IsFocused);

            await Task.Run(() => lowerCts.Cancel(), TestCt);
            await Assert.ThrowsAsync<OperationCanceledException>(() => lowerAnswer);
            Assert.IsTrue(lower.Result.IsCompleted, "The canceled dialog was still open as its caller heard of the cancel.");
            Assert.AreSame(upper, host.DialogContent.Content);
            Settle();
            Assert.IsTrue(upper.YesButton.IsFocused, "The focus left the button the person was on.");
            Assert.IsFalse(host.Host.IsEnabled, "The page came back under a dialog still open.");

            upper.Close(true);
            Assert.IsTrue(await upperAnswer);
            Settle();
            Assert.IsFalse(host.DialogLayer.IsVisible);
            Assert.IsTrue(host.Host.IsEnabled);
        });
    }
}
