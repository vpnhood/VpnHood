using VpnHood.AppLogic.Api;
using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.Desktop.Abstractions;

namespace VpnHood.AppHosting.WebView.Windows;

// What the window is drawn with, read from the app before it is made (WindowsWebViewUi).
internal class WebViewWindowParams
{
    public required VpnHoodApi Api { get; init; }

    // the page's address, which a rebind moves (DesktopUiParams.ApiUrlProvider)
    public required IDesktopApiUrlProvider ApiUrlProvider { get; init; }
    public required string AppName { get; init; }
    public required bool IsTv { get; init; }

    // the theme's colours, for the window's ground and its title bar
    public required ThemeColors Colors { get; init; }

    // the shape the window takes on its screen (DesktopWindowFit)
    public required DesktopWindowFitOptions WindowFit { get; init; }

    // the web view's profile, in the person's own folder
    public required string WebViewDataPath { get; init; }

    // the app runs in this process and ends with the window (DesktopUiParams.KeepRunningWhileConnected)
    public required bool IsAppInProcess { get; init; }
}
