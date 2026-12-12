using VpnHood.AppHosting.WebView.Windows.WinNative;

namespace VpnHood.AppHosting.WebView.Windows;

// A canceled message's close (WindowsWebViewUi.RunMessage), asked of its thread's box again and again until the
// message's run stops it, as a cancel may come before Windows has made the box. The run joins it before its thread can
// show another box, which a close it was about to ask would end too.
internal sealed class MessageCloser(uint threadId, CancellationToken stopToken)
{
    private static readonly TimeSpan CloseInterval = TimeSpan.FromMilliseconds(100);
    private Task _task = Task.CompletedTask;

    // its end, once the run's stop has come
    public Task Task => Volatile.Read(ref _task);

    // from the cancel's callback, which comes once at most and before the run's stop
    public void Start()
    {
        Volatile.Write(ref _task, Close());
    }

    // off the box's thread throughout, so the run's join needs no message loop there
    private async Task Close()
    {
        try {
            while (true) {
                Win32MessageBox.Close(threadId);
                await Task.Delay(CloseInterval, stopToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) {
            // the run's stop
        }
    }
}
