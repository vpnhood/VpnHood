using System.Runtime.InteropServices.JavaScript;

namespace VpnHood.AppHosting.Avalonia.Browser;

// BrowserExport.js: how the page hands the person something (AvaloniaUiHosting.DownloadText and CopyText), loads itself
// again (ReloadPage), and leaves for another page and comes back (LeavePage, ReturnedUrl). Avalonia's own copy stays where the
// browser gives the page a clipboard: https, or the device's own page on loopback.
internal static partial class BrowserExport
{
    private const string ModuleName = "VhBrowserExport";

    // pageUrl: the page's address, with that of a return after "#", as the app's web host puts it there
    public static async Task RegisterAsync(Uri pageUrl, CancellationToken cancellationToken)
    {
        await BrowserScript.ImportAsync(ModuleName, cancellationToken);
        AvaloniaUiHosting.DownloadText = Download;
        AvaloniaUiHosting.ReloadPage = Reload;
        AvaloniaUiHosting.LeavePage = url => Leave(url.AbsoluteUri);
        if (pageUrl.Fragment.StartsWith("#/", StringComparison.Ordinal)) {
            AvaloniaUiHosting.ReturnedUrl = new Uri(pageUrl, pageUrl.Fragment[1..]);
            ClearFragment();
        }

        if (!HasClipboard())
            AvaloniaUiHosting.CopyText = CopyOrThrow;
    }

    private static bool HasClipboard()
    {
        using var navigator = JSHost.GlobalThis.GetPropertyAsJSObject("navigator");
        using var clipboard = navigator?.GetPropertyAsJSObject("clipboard");
        return clipboard != null;
    }

    private static void CopyOrThrow(string text)
    {
        if (!Copy(text))
            throw new InvalidOperationException("The browser did not copy the text.");
    }

    [JSImport("download", ModuleName)]
    private static partial void Download(string fileName, string text);

    [JSImport("copy", ModuleName)]
    private static partial bool Copy(string text);

    [JSImport("reload", ModuleName)]
    private static partial void Reload();

    [JSImport("leave", ModuleName)]
    private static partial void Leave(string url);

    [JSImport("clearFragment", ModuleName)]
    private static partial void ClearFragment();
}
