using System.Web;
using VpnHood.AppLogic.App;
using Android.Views;
using Android.Webkit;
using VpnHood.AppLogic.App.Android.Activities;
using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.WebView;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Core.Client.Devices.Android.Utils;
using Uri = System.Uri;
using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// Android IWebView adapter: the only Android-specific code that hosts the page. It owns the Android
// WebView, swapping the activity's content between the loading screen and the WebView, and reports
// the WebView client callbacks to WebViewHost. The WebView-version "please update" redirect is
// Android-specific, so it lives here (it needs the live WebView).
internal sealed class AndroidWebView : IWebView, IDisposable
{
    private readonly IActivityEvent _activityEvent;
    private readonly AndroidWebViewMainActivityOptions _options;
    private readonly ThemeColors _colors;
    private readonly AndroidWebViewWindows _windows = new();
    private NativeWebView? _webView;
    private bool _webViewShown;
    private Uri? _pageUrl; // the address the page came from, at its own server, with the token that server asks for
    private bool _disposed;

    private Activity Activity => _activityEvent.Activity;

    public event EventHandler? PageLoaded;
    public event EventHandler? LoadFailed;
    public event EventHandler? ContentProcessGone;

    public AndroidWebView(IActivityEvent activityEvent, AndroidWebViewMainActivityOptions options,
        ThemeColors colors)
    {
        _activityEvent = activityEvent;
        _options = options;
        _colors = colors;

        // Loading screen shown until the page first renders (swapped out in SetLoading(false)).
        AndroidAppLoader.Init(Activity, colors);
    }

    public void Initialize()
    {
        _webView = new NativeWebView(Activity);
        _webView.Settings.JavaScriptEnabled = true;
        _webView.Settings.DomStorageEnabled = true;
        _webView.Settings.MediaPlaybackRequiresUserGesture = false;
        _webView.Settings.JavaScriptCanOpenWindowsAutomatically = true;
        _webView.Settings.SetSupportMultipleWindows(true);
        if (_colors.WindowBackgroundColor is { } backgroundColor)
            _webView.SetBackgroundColor(backgroundColor.ToAndroidColor());

        var webViewClient = new AndroidWebViewClient(() => _pageUrl);
        webViewClient.PageLoaded += (_, _) => PageLoaded?.Invoke(this, EventArgs.Empty);
        webViewClient.LoadFailed += OnWebViewLoadFailed;
        webViewClient.RenderProcessGone += OnWebViewRenderProcessGone;
        _webView.SetWebViewClient(webViewClient);
        _webView.SetWebChromeClient(new AndroidWebChromeClient(() => _pageUrl, _windows));
        if (VpnHoodApp.Instance.Descriptor.IsDebugMode)
            NativeWebView.SetWebContentsDebuggingEnabled(true);
    }

    public void Load(Uri url)
    {
        // the page's own server, and the token the page reads after "#", which a link it opens to that server needs too
        _pageUrl = url;
        _webView?.LoadUrl(ResolveUrl(url).ToString());
    }

    public void SetLoading(bool isLoading)
    {
        // Android swaps the whole content view rather than overlaying a spinner: the loading screen is
        // already shown (constructor / previous state); when loading finishes we swap to the WebView.
        if (!isLoading)
            ShowWebView();
    }

    public void ShowError(string message)
    {
        // If the WebView itself never came up, guide the user to update Android System WebView;
        // otherwise it's a server-side failure.
        if (_webView == null)
            AndroidWebViewUpdaterPage.ShowWebViewExceptionPage(Activity, new Exception(message));
        else
            AndroidWebViewUpdaterPage.ShowServerExceptionPage(Activity, new Exception(message));
    }

    public void Post(Action action)
    {
        AndroidUtils.RunOnUiThread(Activity, action);
    }

    // --- Android-specific lifecycle helpers the activity handler forwards to ---

    public void OnActivityPause() => _webView?.OnPause();
    public void OnActivityResume() => _webView?.OnResume();
    public bool CanGoBack() => _webView?.CanGoBack() == true;
    public void GoBack() => _webView?.GoBack();

    // The main document could not connect to the loopback server, so Chromium's own error page is on
    // screen. Swap back to the loading screen while WebViewHost reloads — the user must never be
    // left staring at a "can't connect to server" page.
    private void OnWebViewLoadFailed(object? sender, EventArgs e)
    {
        HideWebView();
        LoadFailed?.Invoke(this, EventArgs.Empty);
    }

    // The render process died; the WebView instance is unusable from now on (reloading it does
    // nothing), so it must be destroyed and rebuilt before the host loads the page again.
    private void OnWebViewRenderProcessGone(object? sender, EventArgs e)
    {
        // nothing is built again for an activity that is gone
        if (_disposed)
            return;

        var oldWebView = _webView;
        _webView = null;
        HideWebView(); // detaches the dead WebView by swapping the content view to the loader
        oldWebView?.Destroy();

        Initialize();
        ContentProcessGone?.Invoke(this, EventArgs.Empty);
    }

    private void HideWebView()
    {
        if (!_webViewShown)
            return;

        AndroidAppLoader.Init(Activity, _colors);
        _webViewShown = false;
    }

    private void ShowWebView()
    {
        if (_webViewShown || _webView == null)
            return;

        Activity.SetContentView(_webView);
        _webViewShown = true;

        // Compatibility for Android 9 and below to set the navigation-bar color.
        if (!OperatingSystem.IsAndroidVersionAtLeast(29) && _colors.NavigationBarColor is { } navigationBarColor)
            Activity.Window?.SetNavigationBarColor(navigationBarColor.ToAndroidColor());
    }

    // The bundled page is served from the app's web host; if the installed system WebView is older
    // than the page needs, redirect to the upgrade page instead (mirrors the previous GetLaunchUrl).
    private Uri ResolveUrl(Uri mainUrl)
    {
        if (_webView == null)
            return mainUrl;

        var currentVersion = GetWebViewVersion(_webView);
        if (currentVersion >= _options.WebViewRequiredVersion ||
            currentVersion < 50 || // ignore OSes with a wrong version report such as HarmonyOS
            _options.WebViewUpgradeUrl == null)
            return mainUrl;

        var upgradeUrl = _options.WebViewUpgradeUrl.IsAbsoluteUri
            ? _options.WebViewUpgradeUrl
            : new Uri(mainUrl, _options.WebViewUpgradeUrl);

        var uriBuilder = new UriBuilder(upgradeUrl);
        var query = HttpUtility.ParseQueryString(uriBuilder.Query);
        query["current-version"] = currentVersion.ToString();
        query["required-version"] = _options.WebViewRequiredVersion.ToString();
        uriBuilder.Query = query.ToString();
        return uriBuilder.Uri;
    }

    // Returns 0 when the version can't be determined so ResolveUrl treats it as "don't redirect"
    // (0 < 50) rather than throwing on the load path (which runs outside a try in some callers).
    private static int GetWebViewVersion(NativeWebView webView)
    {
        try {
            var versionName = OperatingSystem.IsAndroidVersionAtLeast(26)
                ? NativeWebView.CurrentWebViewPackage?.VersionName
                : null;

            if (string.IsNullOrWhiteSpace(versionName))
                versionName = GetChromeVersionFromUserAgent(webView.Settings.UserAgentString);

            var parts = versionName.Split('.');
            return parts.Length > 0 ? int.Parse(parts[0]) : 0;
        }
        catch {
            return 0;
        }
    }

    private static string GetChromeVersionFromUserAgent(string? userAgent)
    {
        if (userAgent == null)
            throw new ArgumentNullException(nameof(userAgent));

        var parts = userAgent.Split("Chrome/");
        if (parts.Length < 2)
            throw new ArgumentException("Could not extract Chrome version from user agent.");

        return parts[1].Split(' ').First();
    }

    // The activity's end does not free a WebView: it and its page live on in the process until Destroy, which must come
    // after it has left the view tree
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _windows.DestroyAll();
        var webView = _webView;
        if (webView == null)
            return;

        _webView = null;
        (webView.Parent as ViewGroup)?.RemoveView(webView);
        webView.Destroy();
    }
}
