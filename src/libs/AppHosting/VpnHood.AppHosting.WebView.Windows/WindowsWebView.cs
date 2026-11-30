using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using VpnHood.AppLogic.Api.App;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.WebView.Windows;

// Windows' IWebView adapter, WebView2 in a window of its own (WebView2Window): the only
// WebView2-specific code that hosts the page. When the Edge WebView2 runtime is unavailable it invokes the
// window-provided fallback (open the page in the system browser).
internal sealed class WindowsWebView(WebView2Window window, string userDataPath, bool isTv,
    Action onWebView2Unavailable) : IWebView
{
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsClipChildren = 0x02000000;

    // a loopback link's window: resizable, the size WPF's had
    private const uint PageWindowStyle = WsOverlappedWindow | WsClipChildren;
    private static readonly VhSize PageWindowSize = new(900, 700);

    private CoreWebView2Environment? _environment;
    private CoreWebView2? _coreWebView;
    private Uri? _pendingUrl;
    private string? _localToken;
    private string? _pageOrigin; // the page's scheme, host and port, the one server its token is for

    public event EventHandler? PageLoaded;
    public event EventHandler? LoadFailed;
    public event EventHandler? ContentProcessGone;

    public void Initialize()
    {
        _ = InitializeAsync();
    }

    // On the window's thread throughout (Win32SynchronizationContext): WebView2's objects are that
    // thread's. False where WebView2 could not start, and the window's fallback has run.
    private async Task<bool> InitializeAsync()
    {
        try {
            // The web view's profile is the person's own (DesktopUiParams.UiDataPath). On the TV UI the
            // arrow keys move focus: Chromium's spatial navigation, which Android's WebView turns on by
            // itself for a device without a touchscreen. With it on here too, the TV layout can be
            // walked with a keyboard exactly as a D-pad walks it on the TV.
            var options = new CoreWebView2EnvironmentOptions(isTv ? "--enable-spatial-navigation" : null);
            var environment = await CoreWebView2Environment.CreateAsync(null, userDataPath, options);
            var controller = await window.CreateController(environment);
            var coreWebView = controller.CoreWebView2;
            coreWebView.NewWindowRequested += OnNewWindowRequested;
            coreWebView.NavigationCompleted += OnNavigationCompleted;
            coreWebView.ProcessFailed += OnProcessFailed;
            _environment = environment;
            _coreWebView = coreWebView;

            if (_pendingUrl != null) {
                coreWebView.Navigate(_pendingUrl.ToString());
                _pendingUrl = null;
            }

            return true;
        }
        catch (Exception ex) {
            // Edge WebView2 runtime missing / failed to initialize — fall back to the external browser.
            VhLogger.Instance.LogError(ex, "WebView2 initialization failed.");
            onWebView2Unavailable();
            return false;
        }
    }

    // A link to the page's own server - the log - asks for the token, which no browser can send, so it
    // opens in a window of its own, loaded with the header. Any other link goes to the system browser,
    // another server on this machine too, which the token is not for.
    // Only http and https go to the system browser, as on iOS: the shell would run what any other scheme names.
    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) {
            VhLogger.Instance.LogWarning("The page asked for a window of a link that is no web page's; it is dropped.");
            return;
        }

        if (uri.IsLoopback && uri.GetLeftPart(UriPartial.Authority) == _pageOrigin)
            _ = ShowLoopbackWindow(uri, _localToken);
        else
            WindowsShell.OpenUrl(uri);
    }

    // localToken: the page's as its origin was checked, as a load meanwhile may move both
    private async Task ShowLoopbackWindow(Uri uri, string? localToken)
    {
        try {
            // the page's own environment, so this window keeps to the same user-data folder
            var environment = _environment ?? throw new InvalidOperationException("WebView2 has not started.");
            var page = new WebView2Window(Path.GetFileName(uri.LocalPath), PageWindowStyle, owner: window.Window.Handle,
                background: null, onMessage: null);
            var scale = page.Window.Scale;
            page.Window.SetSize((int)Math.Round(PageWindowSize.Width * scale), (int)Math.Round(PageWindowSize.Height * scale));
            page.Window.Show();

            var controller = await page.CreateController(environment);
            var headers = localToken != null ? $"Authorization: Bearer {localToken}" : "";
            controller.CoreWebView2.NavigateWithWebResourceRequest(
                environment.CreateWebResourceRequest(uri.ToString(), "GET", null, headers));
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

    // The old one's events go, and the next load waits for the new one (Load); where WebView2 cannot start again, the
    // window's fallback opens the page in the browser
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

        window.CloseController();
        if (await InitializeAsync())
            ContentProcessGone?.Invoke(this, EventArgs.Empty);
    }

    public void Load(Uri url)
    {
        // the token the page reads after "#", which a link it opens to its own server needs too
        _localToken = LocalApiToken.Read(url);
        _pageOrigin = url.GetLeftPart(UriPartial.Authority);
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
