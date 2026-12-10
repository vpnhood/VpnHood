using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.WindowsTun;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.AppHosting.Desktop.WindowsTun.Utils;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.WindowsTun;

internal sealed class WindowsDaemonHostFactory(AppInitParams initParams, WindowsDesktopPaths paths) : IAppDaemonHostFactory
{
    // Only an administrator can be the service: the adapter, the routes and the storage's own ACL all
    // need one, which is said here rather than by the adapter failing ten layers down.
    public IAppDaemonHost CreateService(DaemonServiceOptions options)
    {
        if (options.IsGateway)
            throw new NotSupportedException("Windows cannot be a gateway: its kill switch holds its own traffic only.");

        if (!WindowsElevation.IsElevated)
            throw new InvalidOperationException(
                "The VPN service must run as a service or as an administrator: it creates the network adapter and edits the routes. " +
                $"Try: {paths.CommandName} service start");

        var appPaths = new VpnHoodWindowsAppPaths {
            StoragePath = WindowsServiceStorage.Prepare(paths),
            ServiceName = paths.InstanceName,
            VpnHostPath = paths.VpnHostPath,
            IsRemoteAccessKept = options.IsRemoteAccessKept
        };
        var daemonHost = new WindowsDaemonHost(initParams, appPaths, isService: true);

        // the windows and trays an update's setup closed, open again now that the service is up to answer them
        WindowsUiRelaunch.Run(paths);

        // The setup's warning in the service's log too, where support finds it: the setup's own lines close with its
        // window, and the updater's silent setup shows none. Off the start's path, as it reads every file's list.
        _ = Task.Run(WarnOfUnsafeFolder);
        return daemonHost;
    }

    private void WarnOfUnsafeFolder()
    {
        if (WindowsServiceSetup.FindFolderProblem(paths) is { } problem)
            VhLogger.Instance.LogWarning("{Problem}", problem);
    }

    // Its lock in its own storage: a run as the person cannot reach the service's. It starts the VPN host as the
    // service does, under no service's name: the head compiles against nothing of the VPN service's side, and a
    // debugger follows the tunnel in one process under AvaloniaUI.Dev.
    public IAppDaemonHost CreateDev(string storagePath)
    {
        var appPaths = new VpnHoodWindowsAppPaths {
            StoragePath = storagePath,
            LockFolderPath = storagePath,
            VpnHostPath = paths.VpnHostPath
        };
        return new WindowsDaemonHost(initParams, appPaths, isService: false);
    }
}
