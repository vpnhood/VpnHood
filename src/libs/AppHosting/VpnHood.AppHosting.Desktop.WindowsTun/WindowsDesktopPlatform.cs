using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.Core.Client.Devices.WindowsTun;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.WindowsTun;

// The machine facts Windows answers. The app runs in a LocalSystem service, "daemon" under the
// service control manager, which "service install" registers and which stops it with a call; the
// window runs as whoever is signed in, not elevated, and reaches the service over loopback; the
// service's warnings and the window's go to the Application log under the service's name.
internal sealed class WindowsDesktopPlatform : IDesktopPlatform
{
    private readonly WindowsDesktopPaths _paths;

    public WindowsDesktopPlatform(DesktopInitParams initParams)
    {
        _paths = new WindowsDesktopPaths(initParams.AppId);
        var setup = new WindowsServiceSetup(_paths, initParams.AppName, initParams.AccessKeyFileExtensions,
            initParams.AccessKeySchemes);
        var channel = new WindowsDaemonChannel(_paths);
        Instance = new WindowsInstanceController(_paths, setup, channel);
        Channel = channel;
        InstanceSetup = setup;
        DaemonHostFactory = new WindowsDaemonHostFactory(initParams, _paths);
    }

    public IAppDesktopPaths Paths => _paths;
    public IAppInstanceController Instance { get; }
    public IDaemonChannel Channel { get; }
    public ILoopbackPeerCheck PeerCheck { get; } = new WindowsLoopbackPeerCheck();
    public IDesktopSession DesktopSession { get; } = new WindowsDesktopSession();
    public IAppInstanceSetup InstanceSetup { get; }
    public IAppDaemonHostFactory DaemonHostFactory { get; }

    public bool IsAdministrator() => WindowsAdministrators.IsCurrentUser();

    public ILoggerProvider CreateConsoleLoggerProvider() => new ConsoleLoggerProvider();

    public ILoggerProvider CreateSystemLogLoggerProvider() => new WinEventLogLoggerProvider(_paths.InstanceName);

    // Windows' firewall keeps the network from a service's port until a rule lets it in: this one lets in the local
    // subnet alone, where remote access's devices are
    public string GetFirewallCommand(int port) =>
        $"netsh advfirewall firewall add rule name=\"{_paths.InstanceName} remote access\" dir=in action=allow " +
        $"protocol=TCP localport={port} remoteip=localsubnet";

    public Task<int> HostDaemon(DaemonRun run, CancellationToken cancellationToken) =>
        WindowsDaemonService.Host(_paths.InstanceName, run, cancellationToken);

    // The root's launcher, over "current". An update's setup closes the window before it switches the version, and
    // the new service opens it again (WindowsUiRelaunch); this is for a window that outlived one nonetheless.
    public Task StartUiAgain(bool startHidden, CancellationToken cancellationToken)
    {
        if (_paths.InstalledLauncherPath is not { } launcherPath)
            return Task.CompletedTask;

        var startInfo = new ProcessStartInfo { FileName = launcherPath, UseShellExecute = false };
        startInfo.ArgumentList.Add("ui");
        if (startHidden)
            startInfo.ArgumentList.Add("--tray");
        Process.Start(startInfo)?.Dispose();
        return Task.CompletedTask;
    }

    // By Windows' own PowerShell, which asks for an administrator's OK itself (UAC) where this console has none;
    // -quiet: its answer is a line here rather than a message box.
    public async Task<int> RunKillSwitchOffScript(string scriptPath, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false
        };
        string[] arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, "-quiet"];
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ??
                            throw new InvalidOperationException($"Could not run {scriptPath}.");
        await process.WaitForExitAsync(cancellationToken).Vhc();
        return process.ExitCode;
    }
}
