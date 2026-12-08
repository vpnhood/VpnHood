using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// The windows the page opens, each a web view shown nowhere: one is destroyed once its address is handed on, and those
// left, as one closed while blank, when the page's own web view goes. Used on the UI thread alone
internal sealed class AndroidWebViewWindows
{
    private readonly HashSet<NativeWebView> _windows = [];

    public void Add(NativeWebView window)
    {
        _windows.Add(window);
    }

    public void Destroy(NativeWebView window)
    {
        if (_windows.Remove(window))
            window.Destroy();
    }

    public void DestroyAll()
    {
        foreach (var window in _windows)
            window.Destroy();

        _windows.Clear();
    }
}
