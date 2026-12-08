using Android.OS;
using Android.Webkit;
using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// The client of a window the page opens: the window is only a way to its address, which the base hands on, to the report
// viewer or the browser. Its web view is shown nowhere and would live on with the process, so it is destroyed then,
// once the callback has returned
internal sealed class AndroidWindowWebViewClient(Func<Uri?> pageUrl, AndroidWebViewWindows windows)
    : AndroidWebViewClient(pageUrl)
{
    public override bool ShouldOverrideUrlLoading(NativeWebView? webView, IWebResourceRequest? request)
    {
        var isTaken = base.ShouldOverrideUrlLoading(webView, request);
        if (isTaken && webView != null)
            new Handler(Looper.MainLooper ?? throw new InvalidOperationException("Android has no main looper."))
                .Post(() => windows.Destroy(webView));

        return isTaken;
    }
}
