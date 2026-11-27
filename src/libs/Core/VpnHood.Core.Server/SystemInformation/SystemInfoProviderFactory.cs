using VpnHood.Core.Server.Platforms.Linux;
using VpnHood.Core.Server.Platforms.Win;

namespace VpnHood.Core.Server.SystemInformation;

// the server's own reader of its machine, where its host gives none: its OS's, or what .NET knows on another
internal static class SystemInfoProviderFactory
{
    public static ISystemInfoProvider Create()
    {
        if (OperatingSystem.IsLinux())
            return new LinuxSystemInfoProvider();

        if (OperatingSystem.IsWindows())
            return new WinSystemInfoProvider();

        return new BasicSystemInfoProvider();
    }
}
