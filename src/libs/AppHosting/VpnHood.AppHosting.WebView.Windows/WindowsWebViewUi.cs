using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.WebView.Windows.WinNative;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppHosting.WebView.Windows;

/// <summary>
/// Provides the app's web UI in a Win32 window over WebView2, as a desktop head names its UI: the page the app's web
/// host serves, at the address the host hands over, with the window's look read from the app and the UI's content.
/// </summary>
/// <remarks>
/// It runs the window's message loop on the host's STA main thread until the window closes or the run is canceled. It
/// keeps no tray, so a start in the tray ends at once. It uses no UI framework: Windows' own window, message box and
/// taskbar.
/// </remarks>
/// <param name="windowFit">The shape the web UI's layout needs of the window, which a page cannot state.</param>
public class WindowsWebViewUi(DesktopWindowFitOptions windowFit) : IDesktopUi
{
    // the running window, which BringToFront reaches from another thread; or the thread showing the
    // message in its place, while it shows
    private volatile WebViewMainWindow? _window;
    private volatile uint _messageThreadId;

    // The run's launches, once it has the app. Access keys a second launch gave before that, and a Quick Launch, wait
    // for the run's start, as Avalonia's UI keeps them
    private readonly Lock _launchLock = new();
    private readonly List<string> _pendingAccessKeys = [];
    private bool _isQuickLaunchPending;
    private WebViewLaunches? _launches;

    /// <inheritdoc/>
    /// <remarks>
    /// A start in the tray, or a token canceled before the call, returns at once, as it keeps no tray. An access key
    /// the launch was given, and those a second launch gave before, are imported before the window is made, and a Quick
    /// Launch connects beside it; a failure of either is logged, and a second launch's from then on follow them in
    /// turn. A cancel closes the window. Where WebView2 is missing, the page opens in the browser and the run ends;
    /// where the app runs in this process, the window stays on the taskbar, minimized, until it is closed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The window's icon could not be made.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refused the window.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled while the launch's access key was imported or the window's look
    /// was read.
    /// </exception>
    public void Run(DesktopUiParams uiParams, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || uiParams.StartHidden)
            return;

        var imports = StartLaunches(uiParams, cancellationToken);
        try {
            // the run's one wait, on this thread, which has no loop running yet for an await to come back to
            var windowParams = PrepareWindow(uiParams, imports, cancellationToken).VhWaitSync();
            RunWindow(windowParams, cancellationToken);
        }
        finally {
            // a launch after the run, which no window shows, waits for the next run
            lock (_launchLock)
                _launches = null;
        }
    }

    // The launch's access keys imported, then what the window draws with, read before it is made: a window that
    // changes colour under the person is seen, one that appears a moment later is not
    private async Task<WebViewWindowParams> PrepareWindow(DesktopUiParams uiParams, Task imports,
        CancellationToken cancellationToken)
    {
        await imports.ConfigureAwait(false);
        var info = await uiParams.Api.App.GetInfo(cancellationToken).ConfigureAwait(false);
        var colors = await ThemeColors.LoadAsync(uiParams.UiAssetProvider, info.Descriptor.UiTheme, cancellationToken)
            .ConfigureAwait(false);

        return new WebViewWindowParams {
            Api = uiParams.Api,
            ApiUrlProvider = uiParams.ApiUrlProvider,
            AppName = info.Descriptor.AppName,
            IsTv = info.Descriptor.IsTv,
            Colors = colors,
            WindowFit = windowFit,
            WebViewDataPath = Path.Combine(uiParams.UiDataPath, "WebView2"),
            IsAppInProcess = uiParams.KeepRunningWhileConnected
        };
    }

    // on the run's thread, which the window belongs to and its message loop runs on
    private void RunWindow(WebViewWindowParams windowParams, CancellationToken cancellationToken)
    {
        var window = new WebViewMainWindow(windowParams);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new Win32SynchronizationContext(window.Window));
        AppUiContext.Context = new Win32UiContext(window.Window);
        _window = window;
        try {
            using var registration = cancellationToken.Register(() => window.Window.Post(window.Close));
            window.Window.Show();
            Win32Window.RunMessageLoop();
        }
        finally {
            _window = null;
            AppUiContext.Context = null;
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It shows the host's text in a Windows message box with an OK button, as the web UI's words are its page's, which the
    /// app serves. A token canceled before the call returns at once.
    /// </remarks>
    public void RunMessage(DesktopUiMessageParams messageParams, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return;

        var threadId = Win32MessageBox.CurrentThreadId;
        _messageThreadId = threadId;
        using var closerStop = new CancellationTokenSource();
        var closer = new MessageCloser(threadId, closerStop.Token);
        try {
            ShowMessage(messageParams, closer, cancellationToken);
        }
        finally {
            _messageThreadId = 0;

            // The closer ends before this thread can show another box, which a close it was about to ask would end too.
            // It waits on no window of this thread, so the join needs no message loop
            closerStop.Cancel();
            closer.Task.VhWaitSync();
        }
    }

    // the box, until the person or the closer a cancel starts closes it; the cancel's registration goes with it, so no
    // closer starts later
    private static void ShowMessage(DesktopUiMessageParams messageParams, MessageCloser closer,
        CancellationToken cancellationToken)
    {
        using var registration = cancellationToken.Register(closer.Start);
        Win32MessageBox.Show(messageParams.AppName, messageParams.Text, messageParams.Kind);
    }

    // The run's launches, the launch's own key first, then those a second launch gave before, then a Quick Launch, all
    // ahead of a second launch's from here on; the imports' end, which the window waits for, as a Quick Launch runs
    // beside it
    private Task StartLaunches(DesktopUiParams uiParams, CancellationToken cancellationToken)
    {
        lock (_launchLock) {
            var launches = new WebViewLaunches(uiParams.Api);
            var imports = new List<Task>();
            if (uiParams.AccessKey != null)
                imports.Add(launches.ImportAccessKey(uiParams.AccessKey, cancellationToken));

            foreach (var accessKey in _pendingAccessKeys)
                imports.Add(launches.ImportAccessKey(accessKey, cancellationToken));

            if (uiParams.IsQuickLaunch || _isQuickLaunchPending)
                _ = launches.QuickLaunch(cancellationToken);

            _pendingAccessKeys.Clear();
            _isQuickLaunchPending = false;
            _launches = launches;
            return Task.WhenAll(imports);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It asks for the window, or the message box in its place; with neither, it does nothing. Where WebView2 is missing,
    /// the page opens in the browser. The task is already complete, and the token is not read.
    /// </remarks>
    public Task BringToFront(CancellationToken cancellationToken)
    {
        var messageThreadId = _messageThreadId;
        if (_window is { } window)
            window.Window.Post(window.ShowOrOpen);
        else if (messageThreadId != 0)
            Win32MessageBox.BringToFront(messageThreadId);

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It asks the app to import the key and make its server the chosen one, which the page then shows, after the
    /// launches before it; before a run has the app, the key waits for the run's start. A key the app refuses, or a
    /// call that fails, is logged only.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        lock (_launchLock) {
            if (_launches is { } launches)
                return launches.ImportAccessKey(accessKey, cancellationToken);

            _pendingAccessKeys.Add(accessKey);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It asks the app to connect with its chosen location where it can connect, after the launches before it; unlike
    /// the page's Connect, it does not adjust the location first. Before a run has the app, it waits for the run's
    /// start. A failure is logged, and the page shows it where the app keeps it as the state's last error.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task QuickLaunch(CancellationToken cancellationToken)
    {
        lock (_launchLock) {
            if (_launches is { } launches)
                return launches.QuickLaunch(cancellationToken);

            _isQuickLaunchPending = true;
            return Task.CompletedTask;
        }
    }
}
