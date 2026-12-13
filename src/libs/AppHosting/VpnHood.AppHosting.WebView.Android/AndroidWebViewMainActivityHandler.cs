using Android.Runtime;
using Android.Views;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.AppLogic.App.Android.Activities;
using VpnHood.AppLogic.App.Android.Utils;
using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.WebView;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppHosting.WebView.Android;

// Android host for a UI drawn as a web page. All hosting business logic lives in the shared WebViewHost;
// this handler only supplies the Android chrome (content-view timing, hardware back) and forwards the
// activity lifecycle to the host. The WebView mechanics live in AndroidWebView.
internal class AndroidWebViewMainActivityHandler(
    IActivityEvent activityEvent,
    AndroidWebViewMainActivityOptions options)
    : AndroidAppMainActivityHandler(activityEvent, options, WindowBackgroundColor())
{
    private AndroidWebView? _webView;
    private WebViewHost? _host;
    private AndroidBackInvokedCallback? _backInvokedCallback;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _ = CreateContentWhenReady();
    }

    // the theme's window background, for the system bars and the ground behind them (WindowInsetUtils)
    private static async Task<VhColor?> WindowBackgroundColor()
    {
        return (await WebViewTheme.Colors).WindowBackgroundColor;
    }

    // The loading screen and the web view draw with the theme's colours, so they are made once those
    // are read - nothing shows before, where a colour that changed under the user would be seen. The
    // wait comes back to the main looper, where views are made.
    private async Task CreateContentWhenReady()
    {
        try {
            var colors = await WebViewTheme.Colors;
            if (ActivityEvent.Activity.IsDestroyed)
                return; // gone while the look was read

            CreateContent(colors);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create the app's web view.");
        }
    }

    // Experimental. Fixing: Window couldn't find content container view.
    // Some OEMs are subject to this issue, so postpone the content setup.
    private void CreateContent(ThemeColors colors)
    {
        ActivityEvent.Activity.Window?.DecorView.Post(() => {
            try {
                // gone while the post waited: what is made now would outlive the activity
                if (ActivityEvent.Activity.IsDestroyed)
                    return;

                CreateContentNow(colors);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Could not create the app's web view.");
            }
        });
    }

    private void CreateContentNow(ThemeColors colors)
    {
        // the app's own web host: the platform started the app in this process
        var webHost = VpnHoodApp.Instance.LocalWebHost ??
                      throw new InvalidOperationException("This app was given no web host, so its page cannot be shown.");
        _webView = new AndroidWebView(ActivityEvent, options, colors);
        _host = new WebViewHost(_webView, new AppWebViewPageHost(webHost));
        _host.Start();

        // Register back callback for Android 13+ (API 33+) with default priority (0). Android 13-15
        // call it only when the app's manifest sets android:enableOnBackInvokedCallback="true";
        // 16 calls it by default for an app that targets it.
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) {
            _backInvokedCallback = new AndroidBackInvokedCallback(HandleBackInvoked);
            ActivityEvent.Activity.OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(priority: 0,
                _backInvokedCallback);
        }
    }

    protected override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? keyEvent)
    {
        // For Android versions prior to 13 (API 33), handle the back button via OnKeyDown.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) && keyCode == Keycode.Back && _webView?.CanGoBack() == true) {
            _webView.GoBack();
            return true;
        }

        return base.OnKeyDown(keyCode, keyEvent);
    }

    protected override void OnPause()
    {
        base.OnPause();

        if (!AppUiContext.IsPartialIntentRunning)
            _webView?.OnActivityPause();
    }

    protected override void OnResume()
    {
        _host?.OnResume();
        _webView?.OnActivityResume();
        base.OnResume();
    }

    // Each step alone, a failure logged: one that throws leaves the others to run, the base's last, whose release of
    // the app's UI context lets this activity go
    protected override void OnDestroy()
    {
        VhInvoker.TryInvoke("unregister the back callback", LogLevel.Warning, UnregisterBackCallback);
        VhInvoker.TryInvoke("dispose the web host", LogLevel.Warning, () => {
            var host = _host;
            _host = null;
            host?.Dispose();
        });
        VhInvoker.TryInvoke("dispose the web view", LogLevel.Warning, () => {
            var webView = _webView;
            _webView = null;
            webView?.Dispose();
        });
        base.OnDestroy();
    }

    private void UnregisterBackCallback()
    {
        var backInvokedCallback = _backInvokedCallback;
        if (backInvokedCallback == null)
            return;

        _backInvokedCallback = null;
        try {
            ActivityEvent.Activity.OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(backInvokedCallback);
        }
        finally {
            backInvokedCallback.Dispose();
        }
    }

    private void HandleBackInvoked()
    {
        if (_webView?.CanGoBack() == true) {
            _webView.GoBack();
        }
        else {
            // Let the system handle the back action (minimize/close the app).
            ActivityEvent.Activity.Finish();
        }
    }
}
