using VpnHood.AppLogic.App.Utils;
using VpnHood.Core.Client.Devices.Linux;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.LinuxTun;

namespace VpnHood.AppLogic.App.Linux;

// The app as Linux runs it: one per app id on the machine, in a root service. Init takes the
// single-instance lock before anything is built - a second daemon, started by hand or by a unit
// restarted while one still runs, touches nothing, not even the head's options - then starts the
// app and clears what a crashed run left. Stopping it is disposing it, and asynchronously, so the
// tunnel comes down before the process ends. The storage path is the host's (the daemon's folder
// beside its versions), so the init params name no folder here. The VPN service runs in a process of
// its own, the VPN host, which the service starts at a connect.
/// <summary>
/// Provides the app as Linux runs it: in a root service, one per lock folder, with the VPN service in a process of its
/// own, the VPN host, which the service starts at a connect.
/// </summary>
/// <remarks>Stopping it is disposing it, asynchronously, which tries to take the tunnel down before the process ends.</remarks>
public class VpnHoodLinuxApp : Singleton<VpnHoodLinuxApp>, IAsyncDisposable
{
    private readonly FileStream _singleInstanceLock;
    private readonly VpnHoodApp _app;
    private bool _disposed;

    // made once its app is, and registered once its fields are, so no other thread finds it half made
    private VpnHoodLinuxApp(FileStream singleInstanceLock, VpnHoodApp app) : base(register: false)
    {
        _singleInstanceLock = singleInstanceLock;
        _app = app;
        Register();
    }

    /// <summary>
    /// Starts the app, once: it takes the single-instance lock in the paths' lock folder before anything is built, tries to
    /// remove what a crashed run of the app ID left, without failing where it cannot, then starts the app; a second call
    /// gives the app started already.
    /// </summary>
    /// <param name="initParams">The init params.</param>
    /// <param name="paths">Where the app keeps things, and what the daemon's options ask of it, as its host decides.</param>
    /// <returns>The app.</returns>
    /// <exception cref="OverflowException">A duration in a built-in access key is out of range.</exception>
    /// <exception cref="InvalidDataException">A built-in access key decodes to JSON <c>null</c>.</exception>
    /// <exception cref="System.Text.Json.JsonException">A built-in access key holds no valid access key.</exception>
    /// <exception cref="NotSupportedException">A built-in access key's version is not one the app reads.</exception>
    /// <exception cref="FormatException">
    /// A built-in access key is no valid Base64, or an endpoint or a duration in it is not valid.
    /// </exception>
    /// <exception cref="InvalidOperationException">The core app has started already, outside this class.</exception>
    /// <exception cref="VpnHood.Core.Common.Exceptions.AnotherInstanceIsRunningException">Another instance of the app holds the lock.</exception>
    /// <remarks>
    /// An ad provider that names countries both to include and to exclude fails the start. A start that fails lets go of
    /// the lock and leaves nothing registered, so the host may call it again.
    /// </remarks>
    public static VpnHoodLinuxApp Init(AppInitParams initParams, VpnHoodLinuxAppPaths paths)
    {
        // this process already holds the lock; taking it again would call itself another instance
        if (IsInit)
            return Instance;

        var singleInstanceLock = InstanceLockFile.Take(paths.LockFolderPath, initParams.AppId);
        try {
            return Create(singleInstanceLock, StartApp(initParams, paths));
        }
        catch {
            // or the next try in this process would meet its own lock
            singleInstanceLock.Dispose();
            throw;
        }
    }

    // a wrapper that fails, as one whose registration loses to another's, ends the app it would own
    private static VpnHoodLinuxApp Create(FileStream singleInstanceLock, VpnHoodApp app)
    {
        try {
            return new VpnHoodLinuxApp(singleInstanceLock, app);
        }
        catch {
            app.Dispose();
            throw;
        }
    }

    private static VpnHoodApp StartApp(AppInitParams initParams, VpnHoodLinuxAppPaths paths)
    {
        // its owner's alone, as the installer makes it; one made here is made so too
        Directory.CreateDirectory(paths.StoragePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var context = new AppOptionsContext {
            AppId = initParams.AppId,
            AppName = initParams.AppName,
            AppVersion = initParams.AppVersion,
            StoragePath = paths.StoragePath,
            NoBackupStoragePath = paths.StoragePath, // nothing backs up a desktop app's data
            PackagedAssetProvider = new FolderAssetProvider(AppContext.BaseDirectory)
        };

        var appOptions = initParams.AppOptionsFactory(context);

        // a server may have no window or command asking for the state, and always on must still see a
        // session end
        appOptions.EventWatcherInterval ??= TimeSpan.FromSeconds(1);

        // the service manager stops the daemon with a signal, and the tunnel must end with it
        appOptions.DisconnectOnDispose = true;
        appOptions.KillSwitchOffScriptPath ??= paths.KillSwitchOffScriptPath;

        // the daemon's --remote-access, on a box with no screen; a head that keeps it itself keeps it
        appOptions.IsRemoteAccessKept |= paths.IsRemoteAccessKept;

        // after the lock, so a tun of this app id is never one another of its instances is using, and before
        // the app, whose always on connects as it starts; the adapter's name as LinuxVpnService gives it
        // The app's start, sync as every head's (rule 17): its one block. Its commands end by themselves
        var adapterName = LinuxTunVpnAdapter.GetValidAdapterName(AppUtils.GetAdapterName(appOptions));
        Task.Run(() => LinuxTunVpnAdapter.RemoveLeftovers(initParams.AppId, adapterName, CancellationToken.None))
            .VhWaitSync();

        // a start that fails leaves the device to its maker
        var device = new LinuxDevice(appOptions.StorageFolderPath, vpnHostPath: paths.VpnHostPath,
            isGateway: paths.IsGateway);

        try {
            return VpnHoodApp.Init(device, appOptions);
        }
        catch {
            device.Dispose();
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
