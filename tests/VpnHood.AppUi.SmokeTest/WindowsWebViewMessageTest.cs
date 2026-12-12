using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.WebView.Windows;
using VpnHood.Net.Toolkit.Graphics;

namespace VpnHood.AppUi.SmokeTest;

// The web view UI's one message in the window's place (WindowsWebViewUi.RunMessage, MessageCloser): a canceled
// message's closer asked every box of its thread to close until it saw its own message had ended, so a box the thread
// showed next, between that look and the close, was closed by it. The closer now ends before the thread can show
// another box. It opens real message boxes, so it needs a desktop.
[TestClass]
[TestCategory(UiPageWalkTest.Category)]
public class WindowsWebViewMessageTest
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestMethod]
    public async Task A_canceled_messages_close_leaves_the_threads_next_message_open()
    {
        if (!Environment.UserInteractive)
            Assert.Inconclusive("The boxes need an interactive desktop.");

        var ui = new WindowsWebViewUi(new DesktopWindowFitOptions {
            PhoneSize = new VhSize(400, 800), LandscapeWidth = 1000, MinLandscapeHeight = 600
        });

        using var firstCancel = new CancellationTokenSource();
        using var secondCancel = new CancellationTokenSource();
        var firstToken = firstCancel.Token;
        var secondToken = secondCancel.Token;
        var threadId = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => {
            try {
                threadId.SetResult(ThreadMessageBoxes.CurrentThreadId);
                ui.RunMessage(CreateMessage("The first message."), firstToken);
                ui.RunMessage(CreateMessage("The second message."), secondToken);
                ended.SetResult();
            }
            catch (Exception ex) {
                ended.TrySetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true; // a failed test's box keeps no test host up
        thread.Start();

        try {
            var messageThreadId = await threadId.Task.WaitAsync(Wait, TestCt);
            await ThreadMessageBoxes.WaitFor(messageThreadId, "The first message.", Wait, TestCt);
            await firstCancel.CancelAsync();
            await ThreadMessageBoxes.WaitFor(messageThreadId, "The second message.", Wait, TestCt);

            // a closer still asking, every 100 ms, would have closed it by now
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestCt);
            Assert.AreNotEqual(IntPtr.Zero, ThreadMessageBoxes.Find(messageThreadId, "The second message."));
        }
        finally {
            // the boxes closed and the thread ended before the sources go
            await firstCancel.CancelAsync();
            await secondCancel.CancelAsync();
            await Task.WhenAny(ended.Task, Task.Delay(Wait, CancellationToken.None));
        }

        await ended.Task.WaitAsync(Wait, TestCt);
    }

    private static DesktopUiMessageParams CreateMessage(string text)
    {
        return new DesktopUiMessageParams {
            Kind = DesktopUiMessageKind.Failure, AppName = "VpnHood Test", Text = text, UiAssetProvider = null
        };
    }
}
