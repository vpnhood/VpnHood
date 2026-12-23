using Microsoft.Extensions.Logging;
using VpnHood.Core.Client;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Host;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Net.Quic.MsQuic;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.VpnAdapters.Abstractions;

namespace VpnHood.Test.Device;

public class TestDevice(
    TestHelper testHelper,
    Func<VpnAdapterSettings, IVpnAdapter> vpnAdapterFactory) 
    : IDevice
{
    private readonly CancellationTokenSource _disposeCancellationTokenSource = new();
    private readonly string _vpnServiceFolder = Path.Combine(testHelper.WorkingPath, "VpnService");
    public TestVpnService? VpnService { get; private set; }
    public ISocketFactory SocketFactory => new TestDeviceSocketFactory(this);
    public int BindProcessToVpnFalseCount { get; private set; }
    public int BindProcessToVpnTrueCount { get; private set; }
    public bool LastBindProcessToVpnValue { get; private set; }
    public bool IsQuicSupported => MsQuicClient.IsSupported;
    public bool IsBindProcessToVpnSupported { get; init; } = true;
    public string OsInfo => Environment.OSVersion + ", " + (Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit");
    public DeviceUserAgentInfo UserAgentInfo { get; init; } = new() {
        Platform = "X11; Linux x86_64",
        Browser = DeviceUserAgentInfo.GetChromeBrowser(isMobile: false)
    };
    public string VpnServiceConfigFolder {
        get {
            FolderRead?.Invoke(nameof(VpnServiceConfigFolder));
            return _vpnServiceFolder;
        }
    }

    public string VpnServiceDataFolder {
        get {
            FolderRead?.Invoke(nameof(VpnServiceDataFolder));
            return _vpnServiceFolder;
        }
    }

    public bool IsTv => false;
    public bool IsWaitingForVpnPermission => false;
    public bool IsExcludeAppsSupported => false;
    public bool IsIncludeAppsSupported => false;
    public bool IsAlwaysOnSupported { get; init; } // a desktop's, where a test plays one
    public string? BootId { get; init; }
    public DeviceMemInfo? MemInfo => null;
    public TimeSpan StartServiceDelay { get; set; } = TimeSpan.Zero;
    public TimeSpan StartVpnServiceTimeout { get; init; } = TimeSpan.FromSeconds(20); // a test shortens it

    // the asks to start the service so far
    public int StartVpnServiceCount { get; private set; }

    // whether an ask brings up the test's service; not where a test plays the service itself, its words in the status
    // file and its channel the message client
    public bool StartsService { get; init; } = true;

    // The service's connect, held where a test plays a stop that reaches the service before it: the service is made and
    // listens, and connects once the gate opens
    public Task? ConnectGate { get; set; }

    // completes once a service is made and its connect held at ConnectGate
    public Task ConnectHeld => _connectHeld.Task;
    private readonly TaskCompletionSource _connectHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // the machine's one tunnel, where a test plays a desktop
    public IVpnTunnelLock? TunnelLock { get; init; }

    // the kill switch's block, where a test plays a desktop
    public IVpnKillSwitch? KillSwitch { get; init; }

    // the VPN permission's ask, where a test plays the person: the answer may come late, past the start's cancel
    public Func<CancellationToken, Task>? RequestVpnServiceHandler { get; init; }

    // the start call's own wait once the system has the ask, where a test plays a device whose call returns late,
    // past the start's cancel; the service may come up meanwhile
    public Func<CancellationToken, Task>? StartVpnServiceHandler { get; init; }

    // each client the service makes, before the service follows it: a handler added here runs before the service's
    public Action<VpnHoodClient>? ClientCreated { get; init; }

    // the proxies' connector of each client the service makes, where a test plays one; else the options' own
    public Func<IProxyConnector>? ProxyConnectorFactory { get; init; }

    // the app's channel to the service, where a test plays one; else the loopback TCP one
    public Func<IMessageClient>? MessageClientFactory { get; init; }

    // each read of the service's folders, by the property's name, where a test plays a device whose getter throws
    public Action<string>? FolderRead { get; init; }

    // the installed apps' read, where a test plays a device that lists them; else the device cannot
    public Func<CancellationToken, Task<IReadOnlyList<DeviceAppInfo>>>? InstalledAppsHandler { get; init; }

    public Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken) =>
        InstalledAppsHandler?.Invoke(cancellationToken) ?? throw new NotSupportedException();

    public Task RequestVpnService(IUiContext? uiContext, TimeSpan timeout, CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogDebug("Test VpnService granted by TestDevice.");
        return RequestVpnServiceHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }

    // the service comes up whatever the token says, as the system has the ask
    public Task StartVpnService(CancellationToken cancellationToken)
    {
        StartVpnServiceCount++;
        if (StartsService)
            Task.Run(SimulateStartService, CancellationToken.None);

        return StartVpnServiceHandler?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }

    public IMessageClient CreateMessageClient()
    {
        return MessageClientFactory?.Invoke() ?? new TcpMessageClient(_vpnServiceFolder);
    }

    public void BindProcessToVpn(bool value)
    {
        LastBindProcessToVpnValue = value;
        if (value)
            BindProcessToVpnTrueCount++;
        else
            BindProcessToVpnFalseCount++;
    }

    private async Task SimulateStartService()
    {
        // delay start
        await Task.Delay(StartServiceDelay, _disposeCancellationTokenSource.Token);
        _disposeCancellationTokenSource.Token.ThrowIfCancellationRequested();

        // create service
        if (VpnService == null || VpnService.IsDisposed)
            VpnService = new TestVpnService(_vpnServiceFolder, testHelper.ClientNetFilter, vpnAdapterFactory,
                TunnelLock, KillSwitch, ClientCreated, ProxyConnectorFactory);

        if (ConnectGate is { } connectGate) {
            _connectHeld.TrySetResult();
            await connectGate;
        }

        VpnService.OnConnect();
    }

    // Whether the app's close leaves the service running, as a service in a process of its own, Android's, outlives
    // the app: the test then closes it (DisposeService)
    public bool IsServiceKeptOnDispose { get; init; }

    public void Dispose()
    {
        if (!IsServiceKeptOnDispose)
            DisposeService();
    }

    public void DisposeService()
    {
        VpnService?.Dispose();
        VpnService = null;
    }
}