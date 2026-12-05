using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Linux;
using VpnHood.AppHosting.Desktop.Daemon;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.AppHosting.Desktop.Linux.Utils;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.Core.Client.Devices.Linux;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.Linux;

// The machine facts Linux answers. The installer registers the unit; systemd's signal stops the
// daemon, which the parser turns into the run's cancellation; the daemon's console is the journal where stdout is the journal, so no line
// reaches it twice; and the window writes to the journal's socket, under the instance's name, which
// "service log" reads beside the unit.
internal sealed class LinuxDesktopPlatform : IDesktopPlatform
{
    private readonly LinuxDesktopPaths _paths;

    public LinuxDesktopPlatform(DesktopInitParams initParams)
    {
        _paths = new LinuxDesktopPaths(initParams.AppId);
        Instance = ProcdInstanceController.IsProcdSystem
            ? new ProcdInstanceController(_paths)
            : new LinuxInstanceController(_paths);
        Channel = new LinuxDaemonChannel(_paths);
        DaemonHostFactory = new LinuxDaemonHostFactory(initParams, _paths);
    }

    public IAppDesktopPaths Paths => _paths;
    public IAppInstanceController Instance { get; }
    public IDaemonChannel Channel { get; }
    public ILoopbackPeerCheck PeerCheck { get; } = new LinuxLoopbackPeerCheck();
    public IDesktopSession DesktopSession { get; } = new LinuxDesktopSession();
    public IAppInstanceSetup? InstanceSetup => null;
    public IAppDaemonHostFactory DaemonHostFactory { get; }

    public bool IsAdministrator() => LinuxAdministrators.IsCurrentUser();

    // root's alone, as the folder is (700); none where the service never ran. Only a missing path is none: one that
    // cannot be read, or is no folder, is said, never taken for a service with nothing kept
    public string? GetServiceStoragePath()
    {
        if (!LinuxUser.IsRoot)
            throw new UnauthorizedAccessException($"Run as root: sudo {_paths.CommandName} remote-access reset-password");

        FileAttributes attributes;
        try {
            attributes = File.GetAttributes(_paths.StoragePath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            return null;
        }

        return attributes.HasFlag(FileAttributes.Directory)
            ? _paths.StoragePath
            : throw new IOException($"The service's storage, {_paths.StoragePath}, is not a folder.");
    }

    public IDisposable TakeServiceLock() => InstanceLockFile.Take(_paths.RuntimePath, _paths.AppId);

    public ILoggerProvider CreateConsoleLoggerProvider() => LinuxJournalLogger.IsConsole
        ? new LinuxJournalLoggerProvider()
        : new ConsoleLoggerProvider();

    public ILoggerProvider CreateSystemLogLoggerProvider() => new LinuxJournalSocketLoggerProvider(_paths.InstanceName);

    // most distributions start with no firewall that keeps the network from a port, and a router lets its LAN in
    public string? GetFirewallCommand(int port) => null;

    public Task<int> HostDaemon(DaemonRun run, CancellationToken cancellationToken) =>
        DesktopHost.HostDaemonStoppedBySignal(run, cancellationToken);

    // Root's alone, as the block is: a person's terminal is told to ask sudo, which asks for the password there.
    public async Task<int> RunKillSwitchOffScript(string scriptPath, CancellationToken cancellationToken)
    {
        if (!LinuxUser.IsRoot)
            throw new InvalidOperationException($"Only root can lift the block. Try: sudo {_paths.CommandName} kill-switch off");

        using var process = Start(scriptPath, []);
        await process.WaitForExitAsync(cancellationToken).Vhc();
        return process.ExitCode;
    }

    // As a unit of the person's systemd: a desktop runs the window as a unit of its own - the sign-in tray's is a
    // service (systemd-xdg-autostart-generator) - and a process the window left in it would end with the window.
    // Started directly where there is no such systemd.
    public async Task StartUiAgain(bool startHidden, CancellationToken cancellationToken)
    {
        if (_paths.InstalledLauncherPath is not { } launcherPath)
            return;

        string[] uiArguments = startHidden ? ["ui", "--tray"] : ["ui"];
        try {
            using var systemdRun = Start("systemd-run", ["--user", "--collect", "--quiet", launcherPath, .. uiArguments]);
            await systemdRun.WaitForExitAsync(cancellationToken).Vhc();
            if (systemdRun.ExitCode == 0)
                return;

            VhLogger.Instance.LogWarning("systemd-run could not start the window again (exit {ExitCode}); starting it directly.",
                systemdRun.ExitCode);
        }
        catch (Win32Exception) {
            // no systemd-run here
        }

        Start(launcherPath, uiArguments).Dispose();
    }

    private static Process Start(string fileName, IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo { FileName = fileName, UseShellExecute = false };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        return Process.Start(startInfo) ??
               throw new InvalidOperationException($"Could not run {fileName}.");
    }
}
