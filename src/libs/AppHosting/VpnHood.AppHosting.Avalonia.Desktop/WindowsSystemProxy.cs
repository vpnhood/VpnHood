using System.Runtime.Versioning;
using Microsoft.Win32;

namespace VpnHood.AppHosting.Avalonia.Desktop;

// Whether the person's Windows has a proxy for its apps, which they take while the VPN is on, as Windows keeps it then:
// their Internet settings (Settings > Network > Proxy), the ones WinINET and WinHTTP's callers follow, read where the
// window runs, as the person. A proxy server turned on, or a setup script's address; "Automatically detect settings"
// alone is none, as it is on by default and finds none on most networks.
internal static class WindowsSystemProxy
{
    private const string InternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    [SupportedOSPlatform("windows")]
    public static bool IsSet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(InternetSettingsKey);
        if (key == null)
            return false;

        return IsSet(key.GetValue("ProxyEnable") as int?, key.GetValue("ProxyServer") as string,
            key.GetValue("AutoConfigURL") as string);
    }

    internal static bool IsSet(int? proxyEnable, string? proxyServer, string? autoConfigUrl)
    {
        return (proxyEnable > 0 && !string.IsNullOrWhiteSpace(proxyServer)) || !string.IsNullOrWhiteSpace(autoConfigUrl);
    }
}
