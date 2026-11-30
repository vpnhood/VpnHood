namespace VpnHood.AppHosting.WebView.Windows;

// What a run of the web view UI starts with (WindowsWebViewUi): the access keys to import, and whether to connect.
internal class WebViewUiLaunch
{
    public required IReadOnlyList<string> AccessKeys { get; init; }
    public required bool IsQuickLaunch { get; init; }
}
