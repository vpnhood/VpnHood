using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.WindowsTun;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.WindowsTun;

// The app as Windows runs it: one per app id on the machine, in a LocalSystem service. Init takes the
// single-instance lock before anything is built - a second daemon, started by hand while the service
// runs, touches nothing, not even the head's options - then starts the app. Stopping it is disposing
// it, and asynchronously, so the tunnel comes down before the process ends. The storage path is the
// host's (the service's folder under ProgramData), so the init params name no folder here. What a
// window shows of it - the tray, the window itself - runs in the person's own process, over the API;
// the VPN service runs in a process of its own too, the VPN host, which the service starts at a connect.
/// <summary>
/// Provides the app as Windows runs it: in a service, one per app ID, with the VPN service in a process of its own, the
/// VPN host, which the service starts at a connect; or, with a head's own device, in the head's one process.
/// </summary>
/// <remarks>
/// What a window shows of it runs in the person's own process, over the API. Stopping it is disposing it,
/// asynchronously, which tries to take the tunnel down before the process ends.
/// </remarks>
public class VpnHoodWindowsApp : Singleton<VpnHoodWindowsApp>, IAsyncDisposable
{
    private readonly IDisposable _singleInstanceLock;
    private readonly VpnHoodApp _app;
    private bool _disposed;

    // made once its app is, and registered once its fields are, so no other thread finds it half made
    private VpnHoodWindowsApp(IDisposable singleInstanceLock, VpnHoodApp app) : base(register: false)
    {
        _singleInstanceLock = singleInstanceLock;
        _app = app;
        Register();
    }

    // device: a head's own, where the head runs the VPN service in its one process - a MAUI app, which has no daemon,
    // hands VpnServices.Host.WindowsTun's WindowsInProcessDevice on the same storage; null for the daemon, whose device
    // starts the VPN host (paths.VpnHostPath). The started app owns it; a started app takes no other.
    /// <summary>
    /// Starts the app, once: it takes the single-instance lock before anything is built, then starts the app; a second call
    /// with no device gives the app started already.
    /// </summary>
    /// <param name="initParams">The init params.</param>
    /// <param name="paths">Where the app keeps things, as its host decides.</param>
    /// <param name="device">
    /// The head's own device, where the head runs the VPN service in its one process, as a MAUI app does; or
    /// <see langword="null"/> for the daemon's, which starts the VPN host. The started app owns it; a start that fails
    /// before it makes the app leaves it to the head.
    /// </param>
    /// <returns>The app.</returns>
    /// <exception cref="OverflowException">A duration in a built-in access key is out of range.</exception>
    /// <exception cref="InvalidDataException">A built-in access key decodes to JSON <c>null</c>.</exception>
    /// <exception cref="System.Text.Json.JsonException">A built-in access key holds no valid access key.</exception>
    /// <exception cref="NotSupportedException">A built-in access key's version is not one the app reads.</exception>
    /// <exception cref="FormatException">
    /// A built-in access key is no valid Base64, or an endpoint or a duration in it is not valid.
    /// </exception>
    /// <exception cref="System.ComponentModel.Win32Exception">
    /// Windows refused the administrators' namespace the service's lock is made in, as for a standard user, or, with no
    /// device given, the job the VPN host is to run in.
    /// </exception>
    /// <exception cref="VpnHood.Core.Common.Exceptions.AnotherInstanceIsRunningException">Another instance of the app holds the lock.</exception>
    /// <exception cref="InvalidOperationException">
    /// The app has started already, and a device is given; or the core app has started already, outside this class.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="paths"/> names no VPN host, and no device is given.</exception>
    /// <remarks>
    /// The service's lock is one per app ID on the machine; a run as the person keeps its lock in the paths' lock folder.
    /// An ad provider that names countries both to include and to exclude fails the start. A start that fails lets go
    /// of the lock and leaves nothing registered, so the head may call it again.
    /// </remarks>
    public static VpnHoodWindowsApp Init(AppInitParams initParams, VpnHoodWindowsAppPaths paths, IDevice? device = null)
    {
        // this process already holds the lock; taking it again would call itself another instance
        if (IsInit)
            return device is null
                ? Instance
                : throw new InvalidOperationException("The app has started already, with its device: it takes no other.");

        if (device is null && paths.VpnHostPath is null)
            throw new ArgumentException("The daemon's app needs its VPN host.", nameof(paths));

        IDisposable singleInstanceLock = paths.LockFolderPath is null
            ? ServiceInstanceLock.Take(initParams.AppId)
            : InstanceLockFile.Take(paths.LockFolderPath, initParams.AppId);
        try {
            return Create(singleInstanceLock, StartApp(initParams, paths, device));
        }
        catch {
            // or the next try in this process would meet its own lock
            singleInstanceLock.Dispose();
            throw;
        }
    }

    // a wrapper that fails, as one whose registration loses to another's, ends the app it would own
    private static VpnHoodWindowsApp Create(IDisposable singleInstanceLock, VpnHoodApp app)
    {
        try {
            return new VpnHoodWindowsApp(singleInstanceLock, app);
        }
        catch {
            app.Dispose();
            throw;
        }
    }

    private static VpnHoodApp StartApp(AppInitParams initParams, VpnHoodWindowsAppPaths paths, IDevice? device)
    {
        Directory.CreateDirectory(paths.StoragePath);
        var context = new AppOptionsContext {
            AppId = initParams.AppId,
            AppName = initParams.AppName,
            AppVersion = initParams.AppVersion,
            StoragePath = paths.StoragePath,
            NoBackupStoragePath = paths.StoragePath, // nothing backs up a desktop app's data
            PackagedAssetProvider = new FolderAssetProvider(AppContext.BaseDirectory)
        };

        var appOptions = initParams.AppOptionsFactory(context);
        appOptions.EventWatcherInterval ??= TimeSpan.FromSeconds(1);

        // No DeviceId: the service's account is every machine's same S-1-5-18, so the install's own id
        // serves (VpnHoodApp.LoadInstallId).

        // the service control manager stops the daemon, and the tunnel must end with it
        appOptions.DisconnectOnDispose = true;

        // the daemon's --remote-access, on a box with no screen; a head that keeps it itself keeps it
        appOptions.IsRemoteAccessKept |= paths.IsRemoteAccessKept;

        // a start that fails leaves the device to its maker: the head's to the head, and the one made here is closed
        if (device != null)
            return VpnHoodApp.Init(device, appOptions);

        var windowsDevice = new WindowsDevice(appOptions.StorageFolderPath, appOptions.IsDebugMode,
            serviceName: paths.ServiceName, vpnHostPath: paths.VpnHostPath);
        try {
            return VpnHoodApp.Init(windowsDevice, appOptions);
        }
        catch {
            windowsDevice.Dispose();
            throw;
        }
    }

    // VpnHoodApp.DisposeAsync disconnects first (DisconnectOnDispose); its plain Dispose would not.
    /// <inheritdoc/>
    /// <remarks>It tries to disconnect the VPN first; a failure to disconnect is logged, not thrown.</remarks>
    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync().Vhc();
        Dispose();
    }

    /// <inheritdoc/>
    /// <remarks>It does not disconnect the VPN first, as <see cref="DisposeAsync"/> does; a second call does nothing.</remarks>
    protected override void Dispose(bool disposing)
    {
        // the daemon's stop deadline may run it while the graceful close ends with it
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        if (disposing) {
            // the app made here, not VpnHoodApp.Instance, which the app's own close may clear between two reads
            _app.Dispose();
            _singleInstanceLock.Dispose();
        }

        base.Dispose(disposing);
    }
}
