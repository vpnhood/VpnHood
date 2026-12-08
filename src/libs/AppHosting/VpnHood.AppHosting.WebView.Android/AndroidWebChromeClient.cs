using Android.OS;
using Android.Webkit;

using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// pageUrl: handed to the window's own client, for the link to the page's own server it opens (AndroidWebViewClient).
// windows: where each window it makes is kept until it is destroyed.
internal class AndroidWebChromeClient(Func<Uri?> pageUrl, AndroidWebViewWindows windows) : WebChromeClient
{
    public override bool OnCreateWindow(NativeWebView? view, bool isDialog, bool isUserGesture, Message? resultMsg)
    {
        if (view?.Context == null || resultMsg?.Obj is not NativeWebView.WebViewTransport transport)
            return false;

        var newWebView = new NativeWebView(view.Context);
        windows.Add(newWebView);
        newWebView.SetWebViewClient(new AndroidWindowWebViewClient(pageUrl, windows));
        transport.WebView = newWebView;
        resultMsg.SendToTarget();
        return true;
    }
}