using Android.Content;
using Android.Graphics;
using Android.Webkit;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Net.Toolkit.Logging;
using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// pageUrl: the address the page came from, at its own web server, which carries the token that server asks for.
internal class AndroidWebViewClient(Func<Uri?> pageUrl) : WebViewClient
{
    public event EventHandler? PageLoaded;
    public event EventHandler? LoadFailed;
    public event EventHandler? RenderProcessGone;
    private string? _mainHost;
    private bool _mainFrameConnectFailed;

    private bool IsMainHost(string? url)
    {
        return _mainHost != null && url != null &&
               _mainHost.Equals(new Uri(url).Host, StringComparison.OrdinalIgnoreCase);
    }

    private bool ShouldOverrideUrl(NativeWebView? webView, string? url)
    {
        if (webView == null || url == null || IsMainHost(url))
            return false;

        // The page opens the log/report via window.open at its own server, on the device. Show it in an in-app
        // viewer (with find + share) with the token that server asks for, instead of an external browser, which can't
        // send it and kicks the user out of the app. Any other link goes to the system browser, another server on the
        // device too, which the token is not for.
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && pageUrl() is { } page && IsPageServer(uri, page) &&
            webView.Context is IActivityEvent activityEvent) {
            AndroidReportViewer.Show(activityEvent, uri, LocalApiToken.Read(page));
            return true;
        }

        try {
            var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(url));
            intent.SetFlags(ActivityFlags.NewTask);
            Application.Context.StartActivity(intent);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, $"Could not launch any activity for {url}");
        }

        return true;
    }

    // The page's own server: a loopback one of the same scheme, host and port as the page's address, as an address's
    // left part names them, with a scheme's default port left out
    private static bool IsPageServer(Uri uri, Uri page)
    {
        return uri.IsLoopback && uri.GetLeftPart(UriPartial.Authority) == page.GetLeftPart(UriPartial.Authority);
    }

    // used for Window.Open such as SendReport
    public override bool ShouldOverrideUrlLoading(NativeWebView? webView, IWebResourceRequest? request)
    {
        return ShouldOverrideUrl(webView, request?.Url?.ToString());
    }

    public override void OnPageStarted(NativeWebView? view, string? url, Bitmap? favicon)
    {
        base.OnPageStarted(view, url, favicon);
        _mainFrameConnectFailed = false; // new navigation, new verdict
    }

    public override void OnReceivedError(NativeWebView? view, IWebResourceRequest? request, WebResourceError? error)
    {
        base.OnReceivedError(view, request, error);

        // Sub-resource failures are the page's own business; only the main document matters here.
        if (request?.IsForMainFrame != true || error == null)
            return;

        VhLogger.Instance.LogWarning("Web view main-frame load failed: {ErrorCode} {Description}",
            error.ErrorCode, error.Description);

        // Only connection-level failures mean the loopback server is unreachable. Anything else —
        // notably ERR_ABORTED (reported as ClientError.Unknown) from our own superseding LoadUrl —
        // must not trigger a reload, or the reload would keep cancelling itself (the Android twin
        // of iOS ignoring NSUrlError.Cancelled).
        if (error.ErrorCode is not (ClientError.Connect or ClientError.Timeout or ClientError.HostLookup
            or ClientError.Io))
            return;

        // Chromium renders its own error page for this navigation and OnPageFinished still fires for
        // it, so flag the navigation to keep that from being reported as a successful load.
        _mainFrameConnectFailed = true;
        LoadFailed?.Invoke(this, EventArgs.Empty);
    }

    // The WebView's render process died (commonly OOM-killed while the app was minimized). Returning
    // true claims the recovery — returning false (the default) makes Android kill the whole app.
    public override bool OnRenderProcessGone(NativeWebView? view, RenderProcessGoneDetail? detail)
    {
        VhLogger.Instance.LogWarning("Web view render process is gone.");
        RenderProcessGone?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public override void OnPageFinished(NativeWebView? view, string? url)
    {
        base.OnPageFinished(view, url);

        // A failed main-frame navigation still "finishes" (Chromium's error page); reporting it as
        // loaded would make the host hide the loader on a dead page.
        if (_mainFrameConnectFailed)
            return;

        _mainHost ??= url != null ? new Uri(url).Host : null;
        PageLoaded?.Invoke(this, EventArgs.Empty);
    }
}