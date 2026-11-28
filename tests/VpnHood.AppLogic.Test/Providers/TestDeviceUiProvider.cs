using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestDeviceUiProvider : NullDeviceUiProvider
{
    public PrivateDns? SystemPrivateDns { get; set; }
    public DeviceProxySettings? DeviceProxySettings { get; set; }

    public override bool IsProxySettingsSupported => true;
    public override DeviceProxySettings? GetProxySettings() => DeviceProxySettings;

    public override PrivateDns? GetPrivateDns() => SystemPrivateDns;
    public override SystemBarsInfo GetBarsInfo(IUiContext uiContext) => SystemBarsInfo.Default;

    // the UI the last settings request was carried out through: which window a request ran as
    public IUiContext? LastSettingsUiContext { get; private set; }
    public override void OpenSettings(IUiContext uiContext) => LastSettingsUiContext = uiContext;

    // the local network as Android 17 keeps it from an app that targets it: blocked until the person allows it, as the
    // test answers the system's question
    public bool IsLocalNetworkBlocked { get; set; }
    public bool LocalNetworkAnswer { get; set; }
    public int LocalNetworkRequestCount { get; private set; }

    public override bool IsLocalNetworkAllowed => !IsLocalNetworkBlocked;
    public override bool IsRequestLocalNetworkSupported => IsLocalNetworkBlocked;

    public override Task<bool> RequestLocalNetwork(IUiContext uiContext, CancellationToken cancellationToken)
    {
        LocalNetworkRequestCount++;
        IsLocalNetworkBlocked = !LocalNetworkAnswer;
        return Task.FromResult(LocalNetworkAnswer);
    }

    // what the app last asked of the screen's idle sleep
    public bool IsScreenKeptOn { get; private set; }

    public override Task KeepScreenOn(IUiContext uiContext, bool value)
    {
        IsScreenKeptOn = value;
        return Task.CompletedTask;
    }
}