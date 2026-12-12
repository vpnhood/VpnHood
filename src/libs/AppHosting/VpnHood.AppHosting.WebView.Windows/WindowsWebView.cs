using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.WebView.Windows;

// Windows' IWebView adapter, WebView2 in a window of its own (WebView2Window): the only
// WebView2-specific code that hosts the page. When the Edge WebView2 runtime is unavailable it invokes the
// window-provided fallback (open the page in the system browser).
internal sealed class WindowsWebView(WebView2Window window, string userDataPath, bool isTv,
    Action onWebView2Unavailable) : IWebView
{
    // a browser process that ends while the web view is made again, as one being updated or ended by hand
    private const int RecreateAttempts = 5;
    private static readonly TimeSpan RecreateRetryDelay = TimeSpan.FromSeconds(1);

    private CoreWebView2Environment? _environment;
    private CoreWebView2? _coreWebView;
    private Uri? _pendingUrl;
    private readonly PageServer _pageServer = new(); // the one server the page's token is for
    private readonly List<LoopbackWindow> _loopbackWindows = []; // the window's thread's alone

    public event EventHandler? PageLoaded;
    public event EventHandler? LoadFailed;
    public event EventHandler? ContentProcessGone;

    public void Initialize()
    {
        _ = Start();
    }

    private async Task Start()
    {
        try {
            await InitializeAsync();
        }
        catch (Exception ex) {
            // Edge WebView2 runtime missing / failed to initialize — fall back to the external browser.
            VhLogger.Instance.LogError(ex, "WebView2 initialization failed.");
            onWebView2Unavailable();
        }
    }

    // On the window's thread throughout (Win32SynchronizationContext): WebView2's objects are that
    // thread's. Its events are taken last, so an attempt that fails leaves none behind to start another.
    private async Task InitializeAsync()
    {
        // The web view's profile is the person's own (DesktopUiParams.UiDataPath). On the TV UI the
        // arrow keys move focus: Chromium's spatial navigation, which Android's WebView turns on by
        // itself for a device without a touchscreen. With it on here too, the TV layout can be
        // walked with a keyboard exactly as a D-pad walks it on the TV.
        var options = new CoreWebView2EnvironmentOptions(isTv ? "--enable-spatial-navigation" : null);
        var environment = await CoreWebView2Environment.CreateAsync(null, userDataPath, options);

        // none where the window went meanwhile, and its run with it
        if (await window.CreateController(environment) is not { } controller)
            return;

        var coreWebView = controller.CoreWebView2;
        if (_pendingUrl != null)
            coreWebView.Navigate(_pendingUrl.ToString());

        coreWebView.NewWindowRequested += OnNewWindowRequested;
        coreWebView.NavigationCompleted += OnNavigationCompleted;
        coreWebView.ProcessFailed += OnProcessFailed;
        _environment = environment;
        _coreWebView = coreWebView;
        _pendingUrl = null;
    }

    // A link to the page's own server - the log - asks for the token, which no browser can send, so it
    // opens in a window of its own, loaded with the header. Any other link goes to the shell: a web page's
    // to the system browser, another server on this machine too, which the token is not for, and a mail's
    // to the mail app.
    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (ToShellLink(e.Uri) is not { } uri) {
            VhLogger.Instance.LogWarning(
                "The page asked for a window of a link that is no web page's or mail's; it is dropped.");

            return;
        }

        if (_pageServer.IsOwn(uri))
            _ = ShowLoopbackWindow(uri);
        else
            VhInvoker.TryInvoke("open a link the page asked for", LogLevel.Warning, () => WindowsShell.OpenUrl(uri));
    }

    // Only http, https and mailto, as written: the shell would run what any other scheme names
    internal static Uri? ToShellLink(string uriString)
    {
        return Uri.TryCreate(uriString, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps ||
                uri.Scheme == Uri.UriSchemeMailto)
            ? uri
            : null;
    }

    // the window checks the page's server again, and takes its token, right before it loads
    private async Task ShowLoopbackWindow(Uri uri)
    {
        try {
            // the page's own environment, so this window keeps to the same user-data folder
            var environment = _environment ?? throw new InvalidOperationException("WebView2 has not started.");
            var loopbackWindow = new LoopbackWindow(uri, window.Window.Handle, _pageServer,
                onClosed: x => _loopbackWindows.Remove(x));

            _loopbackWindows.Add(loopbackWindow);
            await loopbackWindow.Load(environment);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not open a loopback link in a window of its own.");
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess) {
            PageLoaded?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Only connection-level failures mean the loopback server is unreachable. OperationCanceled
        // is our own superseding Navigate (the WebView2 twin of iOS NSUrlError.Cancelled) and must
        // not trigger a reload, or the reload would keep cancelling itself. Both are debug: the host
        // warns of an unreachable server once per outage (WebViewHost), and a cancel is ours.
        var isUnreachable = e.WebErrorStatus is CoreWebView2WebErrorStatus.ServerUnreachable
            or CoreWebView2WebErrorStatus.Timeout
            or CoreWebView2WebErrorStatus.ConnectionAborted
            or CoreWebView2WebErrorStatus.ConnectionReset
            or CoreWebView2WebErrorStatus.Disconnected
            or CoreWebView2WebErrorStatus.CannotConnect
            or CoreWebView2WebErrorStatus.HostNameNotResolved;

        VhLogger.Instance.Log(isUnreachable || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled
            ? LogLevel.Debug
            : LogLevel.Warning, "WebView2 navigation failed: {Status}", e.WebErrorStatus);
        if (isUnreachable)
            LoadFailed?.Invoke(this, EventArgs.Empty);
    }

    // The page's own process gone or hung: a reload makes it again. The browser process gone takes the whole web view
    // with it, which is made again first, in a new environment. Any other process - the GPU's, a frame's, a utility -
    // WebView2 makes again by itself, and the page goes on.
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        VhLogger.Instance.LogWarning("WebView2 process failed: {Kind}", e.ProcessFailedKind);
        switch (e.ProcessFailedKind) {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _ = Recreate();
                break;

            case CoreWebView2ProcessFailedKind.RenderProcessExited:
            case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                ContentProcessGone?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    // The old one's events go, with the loopback windows' web views, which its process took too, and the next load
    // waits for the new one (Load); the loopback windows load their links again in it. A process that ends again while
    // the new one is made, as one being updated, is given a few more tries; where WebView2 cannot start again, the
    // loopback windows close and the window's fallback opens the page in the browser.
    private async Task Recreate()
    {
        var oldWebView = _coreWebView;
        _coreWebView = null;
        _environment = null;
        if (oldWebView != null)
            VhInvoker.TryInvoke("let the gone web view's events go", LogLevel.Warning, () => {
                oldWebView.NewWindowRequested -= OnNewWindowRequested;
                oldWebView.NavigationCompleted -= OnNavigationCompleted;
                oldWebView.ProcessFailed -= OnProcessFailed;
            });

        foreach (var loopbackWindow in _loopbackWindows)
            loopbackWindow.CloseWebView();

        for (var attempt = 1; !await TryRecreate(attempt); attempt++) {
            if (attempt == RecreateAttempts) {
                foreach (var loopbackWindow in _loopbackWindows.ToArray())
                    loopbackWindow.Close();

                onWebView2Unavailable();
                return;
            }

            await Task.Delay(RecreateRetryDelay);
        }

        ContentProcessGone?.Invoke(this, EventArgs.Empty);
        await LoadLoopbackWindows();
    }

    private async Task<bool> TryRecreate(int attempt)
    {
        window.CloseController();
        try {
            await InitializeAsync();
            return true;
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(attempt < RecreateAttempts ? LogLevel.Warning : LogLevel.Error, ex,
                "Could not make the web view again. Attempt: {Attempt}/{Attempts}", attempt, RecreateAttempts);

            return false;
        }
    }

    // A window that closes meanwhile drops from the list, which is copied first. A remake begun meanwhile has taken the
    // environment, and loads them itself. Each window checks the page's server, which may have moved since it opened,
    // and takes the page's token as it is then, once its web view is there.
    private async Task LoadLoopbackWindows()
    {
        foreach (var loopbackWindow in _loopbackWindows.ToArray()) {
            if (_environment is not { } environment)
                return;

            try {
                await loopbackWindow.Load(environment);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Could not load a loopback link's window again; it is closed.");
            }
        }
    }

    public void Load(Uri url)
    {
        _pageServer.Set(url);
        if (_coreWebView != null)
            _coreWebView.Navigate(url.ToString());
        else
            _pendingUrl = url; // navigate once WebView2 has started
    }

    public void SetLoading(bool isLoading)
    {
        // The window shows no separate loading indicator.
    }

    public void ShowError(string message)
    {
        VhLogger.Instance.LogError("Web view host error: {Message}", message);
        onWebView2Unavailable();
    }

    public void Post(Action action)
    {
        window.Window.Post(action);
    }
}
