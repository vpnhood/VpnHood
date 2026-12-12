using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.Avalonia.Desktop;

// A run's launches, the access keys to import and the Quick Launches, one after another on the UI thread, each to its
// end before the next starts: an import makes its key's server the chosen one, which a Quick Launch after it connects
// to, and a key a launch gives during a Quick Launch is imported after its connect. A step that throws is logged, and
// the rest go on. The window shows beside them, as a connect may take long.
internal sealed class AvaloniaLaunches(VpnHoodAvaloniaAppBase ui)
{
    private readonly Lock _lock = new();
    private Task _last = Task.CompletedTask;

    // the launches so far, at their end, as a test waits for them
    internal Task Last {
        get {
            lock (_lock)
                return _last;
        }
    }

    public void ImportAccessKey(string accessKey)
    {
        lock (_lock)
            _last = ImportAccessKeyAfter(_last, accessKey);
    }

    public void QuickLaunch()
    {
        lock (_lock)
            _last = QuickLaunchAfter(_last);
    }

    private async Task ImportAccessKeyAfter(Task previous, string accessKey)
    {
        await previous;
        await Dispatcher.UIThread.InvokeAsync(() => VhInvoker.TryInvokeAsync("import a launch's access key",
            LogLevel.Error, () => ui.ImportAccessKey(accessKey, CancellationToken.None)));
    }

    private async Task QuickLaunchAfter(Task previous)
    {
        await previous;
        await Dispatcher.UIThread.InvokeAsync(() => VhInvoker.TryInvokeAsync("connect for a Quick Launch",
            LogLevel.Error, () => ui.QuickLaunch(CancellationToken.None)));
    }
}
