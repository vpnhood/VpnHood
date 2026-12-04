using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Linux;

// The instance on OpenWrt, whose service manager is procd, not systemd: an init script named after the install, as the
// unit is elsewhere, which the router's package places; its log is logd's, which logread prints. Driven as
// LinuxInstanceController drives systemd, the child on this process's streams, only its exit code back. OpenWrt runs
// everything as root, so nothing is elevated.
internal class ProcdInstanceController(IAppDesktopPaths paths) : IAppInstanceController
{
    private string InitScriptPath => Path.Combine("/etc/init.d", paths.InstanceName);

    // procd without systemd, as OpenWrt runs it; a machine with both is systemd's
    public static bool IsProcdSystem => File.Exists("/sbin/procd") && !Directory.Exists("/run/systemd/system");

    public string NotRunningHint =>
        $"The {paths.InstanceName} service is not running. Start it with: {InitScriptPath} start";

    // An install without its init script has no instance to run, which procd cannot be asked about.
    public async Task<bool> IsRunning(CancellationToken cancellationToken) =>
        File.Exists(InitScriptPath) && await RunScript("running", cancellationToken).Vhc() == 0;

    public async Task Start(bool mayRegister, CancellationToken cancellationToken)
    {
        if (!File.Exists(InitScriptPath) || await RunScript("start", cancellationToken).Vhc() != 0)
            throw new InvalidOperationException(
                $"Could not start {paths.InstanceName}. See: {paths.CommandName} service log");
    }

    public Task<int> Stop(CancellationToken cancellationToken) => RunScript("stop", cancellationToken);

    public Task<int> Restart(CancellationToken cancellationToken) => RunScript("restart", cancellationToken);

    public Task<int> ShowStatus(CancellationToken cancellationToken) => RunScript("status", cancellationToken);

    // logd keeps the service's lines, a start that failed before the app opened its log included, under the name procd
    // gives them, the executable's.
    public Task<int> ShowOfflineLog(bool follow, int lines, CancellationToken cancellationToken)
    {
        string[] arguments = follow
            ? ["logread", "-f", "-e", paths.InstanceName]
            : ["logread", "-l", lines.ToString(), "-e", paths.InstanceName];
        return LinuxInstanceController.Run(arguments, cancellationToken, elevate: false);
    }

    private Task<int> RunScript(string verb, CancellationToken cancellationToken) =>
        LinuxInstanceController.Run([InitScriptPath, verb], cancellationToken, elevate: false);
}
