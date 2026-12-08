using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.WebView.Windows;

// A link to the page's own server - the log - in a window of its own, loaded with the page's token, which no browser
// can send. It keeps the link: a web view lives in its browser process, and one that ends takes this window's with it,
// for the page's web view to load the link again in the next (Load).
internal sealed class LoopbackWindow
{
    private const uint WsOverlappedWindow = 0x00CF0000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WmDestroy = 0x0002;
    private const int HttpStatusBadRequest = 400;

    // resizable, the size WPF's had
    private const uint WindowStyle = WsOverlappedWindow | WsClipChildren;
    private static readonly VhSize WindowSize = new(900, 700);

    private readonly WebView2Window _window;
    private readonly PageServer _pageServer;
    private readonly Action<LoopbackWindow> _onClosed;
    private int _loadNumber; // the latest load's, whose navigation alone decides the window

    public Uri Uri { get; }

    // Shown at once, and empty until its first Load; onClosed runs as the window goes.
    public LoopbackWindow(Uri uri, IntPtr owner, PageServer pageServer, Action<LoopbackWindow> onClosed)
    {
        Uri = uri;
        _pageServer = pageServer;
        _onClosed = onClosed;
        _window = new WebView2Window(Path.GetFileName(uri.LocalPath), WindowStyle, owner, background: null, OnMessage);
        var scale = _window.Window.Scale;
        _window.Window.SetSize((int)Math.Round(WindowSize.Width * scale), (int)Math.Round(WindowSize.Height * scale));
        _window.Window.Show();
    }

    // On the window's thread: a web view of the environment's, in place of one a gone browser process left, with the
    // link loaded in it, by the page's server and token as they are once the web view is there: a link of a server the
    // page no longer uses closes the window. So does a load that fails, its server unreachable or answering an HTTP
    // error, as a refused token, rather than stay open, empty or on an error page; iOS shows no viewer then either. A
    // load that a later one, or the window's end, has made stale meanwhile does nothing.
    public async Task Load(CoreWebView2Environment environment)
    {
        var loadNumber = ++_loadNumber;
        try {
            _window.CloseController();
            if (await _window.CreateController(environment) is not { } controller)
                return;

            if (!_pageServer.IsOwn(Uri)) {
                VhLogger.Instance.LogDebug("A loopback link's server is no longer the page's; its window is closed.");
                Close();
                return;
            }

            // The load's own navigation decides, or the one a reload the person asks for puts in its place before it
            // ends; once one has ended, later ones are theirs. A navigation replaced so ends aborted, before its response
            // came, or canceled, after, and its end may come before the replacing one starts: no verdict either way.
            var webView = controller.CoreWebView2;
            var isDecided = false;
            ulong? navigationId = null;
            webView.NavigationStarting += (_, e) => {
                if (!isDecided)
                    navigationId = e.NavigationId;
            };

            webView.NavigationCompleted += (_, e) => {
                if (isDecided || e.NavigationId != navigationId || e.WebErrorStatus is
                        CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.OperationCanceled)
                    return;

                isDecided = true;
                OnLoadCompleted(loadNumber, e);
            };

            var headers = _pageServer.LocalToken != null ? $"Authorization: Bearer {_pageServer.LocalToken}" : "";
            webView.NavigateWithWebResourceRequest(
                environment.CreateWebResourceRequest(Uri.ToString(), "GET", null, headers));
        }
        catch {
            Close();
            throw;
        }
    }

    private void OnLoadCompleted(int loadNumber, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (loadNumber != _loadNumber || (e.IsSuccess && e.HttpStatusCode < HttpStatusBadRequest))
            return;

        VhLogger.Instance.LogWarning(
            "A loopback link's window could not load it, and is closed. Status: {Status}, HttpStatusCode: {HttpStatusCode}",
            e.WebErrorStatus, e.HttpStatusCode);

        Close();
    }

    // On the window's thread: the web view of a browser process that has ended, which takes no message more, and one
    // still being made; the load in it ends with it, so its late failure closes nothing.
    public void CloseWebView()
    {
        _loadNumber++;
        _window.CloseController();
    }

    public void Close()
    {
        _window.Window.Destroy();
    }

    private IntPtr? OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmDestroy)
            _onClosed(this);

        return null;
    }
}
