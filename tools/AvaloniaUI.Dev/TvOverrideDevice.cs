using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;

namespace VpnHood.App.AvaloniaUI.Dev;

// A device that answers IsTv as it is told to, and leaves every other answer to the real one.
// IsTv is the device's word (AppDescriptor.IsTv reads it, or the /tv-mode debug command), and this
// host wants the answer for this run, from its command line.
internal sealed class TvOverrideDevice(IDevice inner, bool isTv) : IDevice
{
    public bool IsTv => isTv;
    public string VpnServiceConfigFolder => inner.VpnServiceConfigFolder;
    public string VpnServiceDataFolder => inner.VpnServiceDataFolder;
    public bool IsExcludeAppsSupported => inner.IsExcludeAppsSupported;
    public bool IsIncludeAppsSupported => inner.IsIncludeAppsSupported;
    public bool IsBindProcessToVpnSupported => inner.IsBindProcessToVpnSupported;
    public bool IsQuicSupported => inner.IsQuicSupported;
    public bool IsAlwaysOnSupported => inner.IsAlwaysOnSupported;
    public string? BootId => inner.BootId;
    public IVpnKillSwitch? KillSwitch => inner.KillSwitch;
    public string OsInfo => inner.OsInfo;
    public DeviceUserAgentInfo UserAgentInfo => inner.UserAgentInfo;
    public DeviceMemInfo? MemInfo => inner.MemInfo;
    public bool IsWaitingForVpnPermission => inner.IsWaitingForVpnPermission;

    public Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken)
    {
        return inner.GetInstalledApps(cancellationToken);
    }

    public Task RequestVpnService(IUiContext? uiContext, TimeSpan timeout, CancellationToken cancellationToken)
    {
        return inner.RequestVpnService(uiContext, timeout, cancellationToken);
    }

    public Task StartVpnService(CancellationToken cancellationToken)
    {
        return inner.StartVpnService(cancellationToken);
    }

    public IMessageClient CreateMessageClient()
    {
        return inner.CreateMessageClient();
    }

    public void BindProcessToVpn(bool value)
    {
        inner.BindProcessToVpn(value);
    }

    public void Dispose()
    {
        inner.Dispose();
    }
}
