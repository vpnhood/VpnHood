using System.IO;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.WebView.Windows.WinNative;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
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
    // how often a canceled message asks its box to close until the box has gone
    private static readonly TimeSpan MessageCloseInterval = TimeSpan.FromMilliseconds(100);

    // the running window, which BringToFront reaches from another thread; or the thread showing the
    // message in its place, and that message's number while it shows
    private volatile WebViewMainWindow? _window;
    private volatile uint _messageThreadId;
    private int _messageNumber;
    private volatile int _shownMessageNumber;

    // The app, once a run has it. Access keys a second launch gave before that, and a Quick Launch, wait for the run's
    // start, as Avalonia's UI keeps them
    private readonly Lock _apiLock = new();
    private readonly List<string> _pendingAccessKeys = [];
    private bool _isQuickLaunchPending;
    private VpnHoodApi? _api;

    /// <inheritdoc/>
    /// <remarks>
    /// A start in the tray, or a token canceled before the call, returns at once, as it keeps no tray. An access key the
    /// launch was given, and those a second launch gave before, are imported before the window is made, and a Quick
    /// Launch connects beside it; a failure of either is logged. A cancel closes the window. Where WebView2 is missing,
    /// the page opens in the browser and the run ends; where the app runs in this process, the window stays on the
    /// taskbar, minimized, until it is closed.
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

        var launch = TakeLaunch(uiParams);
        try {
            // the run's one wait, on this thread, which has no loop running yet for an await to come back to
            var windowParams = PrepareWindow(uiParams, launch, cancellationToken).VhWaitSync();
            RunWindow(windowParams, cancellationToken);
        }
        finally {
            // a launch after the run, which no window shows, waits for the next run
            lock (_apiLock)
                _api = null;
        }
    }

    // The launch's access keys imported and its Quick Launch begun, then what the window draws with, read before it is
    // made: a window that changes colour under the person is seen, one that appears a moment later is not
    private async Task<WebViewWindowParams> PrepareWindow(DesktopUiParams uiParams, WebViewUiLaunch launch,
        CancellationToken cancellationToken)
    {
        foreach (var accessKey in launch.AccessKeys)
            await ImportAccessKey(uiParams.Api, accessKey, cancellationToken).ConfigureAwait(false);

        // beside the window, which a connect would keep waiting for its whole length
        if (launch.IsQuickLaunch)
            _ = QuickLaunch(uiParams.Api, cancellationToken);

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
        var messageNumber = Interlocked.Increment(ref _messageNumber);
        _messageThreadId = threadId;
        _shownMessageNumber = messageNumber;
        try {
            using var registration =
                cancellationToken.Register(() => _ = CloseMessage(threadId, messageNumber, CancellationToken.None));
            Win32MessageBox.Show(messageParams.AppName, messageParams.Text, messageParams.Kind);
        }
        finally {
            _shownMessageNumber = 0;
            _messageThreadId = 0;
        }
    }

    // A cancel may come before Windows has made the box, which a close then finds nowhere: the close is asked again until
    // this message's run has ended
    private async Task CloseMessage(uint threadId, int messageNumber, CancellationToken cancellationToken)
    {
        while (_shownMessageNumber == messageNumber) {
            Win32MessageBox.Close(threadId);
            await Task.Delay(MessageCloseInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    // the run's access keys, the launch's own first, and whether it is a Quick Launch; from here a second launch's go
    // straight to the app
    private WebViewUiLaunch TakeLaunch(DesktopUiParams uiParams)
    {
        lock (_apiLock) {
            _api = uiParams.Api;
            var accessKeys = new List<string>();
            if (uiParams.AccessKey != null)
                accessKeys.Add(uiParams.AccessKey);

            accessKeys.AddRange(_pendingAccessKeys);
            _pendingAccessKeys.Clear();
            var isQuickLaunch = uiParams.IsQuickLaunch || _isQuickLaunchPending;
            _isQuickLaunchPending = false;
            return new WebViewUiLaunch { AccessKeys = accessKeys, IsQuickLaunch = isQuickLaunch };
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
    /// It asks the app to import the key and make its server the chosen one, which the page then shows; before a run has
    /// the app, the key waits for the run's start. A key the app refuses, or a call that fails, is logged only.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        VpnHoodApi? api;
        lock (_apiLock) {
            api = _api;
            if (api == null)
                _pendingAccessKeys.Add(accessKey);
        }

        return api == null ? Task.CompletedTask : ImportAccessKey(api, accessKey, cancellationToken);
    }

    // Through the app, the key's server made the chosen one: the page has the words, and it shows the server as it
    // reads the configuration again. One the app refuses is in the log only, as the page has no way to be told.
    private static async Task ImportAccessKey(VpnHoodApi api, string accessKey, CancellationToken cancellationToken)
    {
        try {
            var profile = await api.VpnProfiles.AddByAccessKey(accessKey.Trim(), cancellationToken).ConfigureAwait(false);
            var info = await api.App.GetInfo(cancellationToken).ConfigureAwait(false);
            var userSettings = info.UserSettings;
            userSettings.VpnProfileId = profile.VpnProfileId;
            await api.App.SetUserSettings(userSettings, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not import the access key the app was opened with.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It asks the app to connect with its chosen location where it can connect; unlike the page's Connect, it does not
    /// adjust the location first. Before a run has the app, it waits for the run's start. A failure is logged, and the
    /// page shows it where the app keeps it as the state's last error.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task QuickLaunch(CancellationToken cancellationToken)
    {
        VpnHoodApi? api;
        lock (_apiLock) {
            api = _api;
            if (api == null)
                _isQuickLaunchPending = true;
        }

        return api == null ? Task.CompletedTask : QuickLaunch(api, cancellationToken);
    }

    // Through the app, with its chosen server, as the page's Connect does when it has nothing to ask; the page shows
    // the connect as it reads the state. A failure is in the log, and in the state's last error the page shows.
    private static async Task QuickLaunch(VpnHoodApi api, CancellationToken cancellationToken)
    {
        try {
            var state = await api.App.GetState(cancellationToken).ConfigureAwait(false);
            if (state.CanConnect)
                await api.App.Connect(null, null, ConnectPlanId.Normal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not connect for a Quick Launch.");
        }
    }
}
