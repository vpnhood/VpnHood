using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppHosting.WebView.Windows;

// The page's own server and its token, as the page's last load gave them. A link to that server opens in a window of
// its own, which reads both right before it loads (LoopbackWindow), so a server that moved, or a token that changed,
// while the window waited for its web view is seen.
internal sealed class PageServer
{
    private Uri? _url;

    public string? LocalToken { get; private set; }

    // the token the page reads after "#", which a link it opens to its own server needs too
    public void Set(Uri url)
    {
        _url = url;
        LocalToken = LocalApiToken.Read(url);
    }

    // the same scheme, host and port, a default port counted as its number
    public bool IsOwn(Uri uri)
    {
        return _url != null && uri.IsLoopback && Uri.Compare(uri, _url,
            UriComponents.Scheme | UriComponents.Host | UriComponents.StrongPort, UriFormat.SafeUnescaped,
            StringComparison.OrdinalIgnoreCase) == 0;
    }
}
