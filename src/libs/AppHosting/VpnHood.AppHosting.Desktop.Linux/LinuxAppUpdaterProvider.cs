using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Desktop.Daemon.Updaters;
using VpnHood.AppHosting.Desktop.Linux.Utils;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.Linux;

/// <summary>
/// Provides the app's update on Linux, for an install from the website: it hands the package to the installer's own
/// updater, vhupdate (<see cref="DesktopAppUpdaterProvider.UpdaterName"/>), which is the automatic update too.
/// </summary>
/// <remarks>
/// The timer's runs of vhupdate check the feed; an install here hands vhupdate the downloaded package, whose own update
/// code and version it checks. Here it runs as a transient unit of its own, as a child of the service would go with the
/// service the install stops; its output goes to <c>update.log</c> in the storage folder.
/// </remarks>
public sealed class LinuxAppUpdaterProvider : DesktopAppUpdaterProvider
{
    private readonly string _updaterPath;
    private readonly string _installName;
    private readonly string _logPath;

    private LinuxAppUpdaterProvider(string installPath, string installName, string storagePath, Uri updateInfoUrl,
        Version appVersion)
        : base(Path.Combine(storagePath, "updates"), Path.Combine(installPath, MissedFileName), updateInfoUrl,
            appVersion)
    {
        _updaterPath = Path.Combine(installPath, UpdaterName);
        _installName = installName;
        _logPath = Path.Combine(storagePath, "update.log");
    }

    // The updater of the install that holds the app's storage folder, /opt/<name>/storage by default: one is there where
    // the storage folder's parent holds a publish.json that names the feed vhupdate reads too, and none in a debugger's
    // run. Its units are named after the app's assembly, as the installer names them, wherever it installed the app.
    // LinuxAppUpdaterFactory's, off OpenWrt.
    internal static LinuxAppUpdaterProvider? TryCreate(AppOptionsContext context)
    {
        return TryCreate(context.StoragePath, context.AppVersion);
    }

    private static LinuxAppUpdaterProvider? TryCreate(string storagePath, Version appVersion)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(storagePath)) is not { } installPath ||
            ReadUpdateInfoUrl(Path.Combine(installPath, "publish.json")) is not { } updateInfoUrl)
            return null;

        // the installer's name for the install's units (install-client.sh's assemblyName), whatever its folder
        var installName = Assembly.GetEntryAssembly()?.GetName().Name ??
                          throw new InvalidOperationException("The entry assembly has no name, so the install has none.");
        return new LinuxAppUpdaterProvider(installPath, installName, storagePath, updateInfoUrl, appVersion);
    }

    private string TimerName => $"{_installName}Updater.timer";

    /// <summary>Gets whether the updater's timer is on, as the installer left it or the person set it.</summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is <see langword="true"/> where the timer is enabled.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="InvalidOperationException">systemctl could not be run.</exception>
    public override async Task<bool> IsAutomaticUpdateOn(CancellationToken cancellationToken)
    {
        var result = await RunTool("systemctl", ["is-enabled", "--quiet", TimerName], cancellationToken).Vhc();
        return result.ExitCode == 0;
    }

    /// <summary>Turns the updater's timer on or off at once, as the installer does.</summary>
    /// <param name="isOn"><see langword="true"/> to turn it on.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>Turned on, the timer schedules the updater's runs, as its unit sets them.</remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="InvalidOperationException">systemctl could not be run, or could not enable or disable the timer.</exception>
    public override async Task SetAutomaticUpdate(bool isOn, CancellationToken cancellationToken)
    {
        var verb = isOn ? "enable" : "disable";
        var result = await RunTool("systemctl", [verb, "--now", "--quiet", TimerName], cancellationToken).Vhc();
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"systemctl could not {verb} {TimerName}. {result.Error.Trim()}");
    }

    /// <summary>
    /// Asks systemd to start a run of the updater now, through the timer's own unit, as the timer does; a run under way
    /// takes the request.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once systemd has taken the request.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="InvalidOperationException">systemctl could not be run, or could not queue the start.</exception>
    protected override async Task RunUpdater(CancellationToken cancellationToken)
    {
        var unitName = $"{_installName}Updater.service";
        var result = await RunTool("systemctl", ["start", "--no-block", unitName], cancellationToken).Vhc();
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"systemctl could not start {unitName}. {result.Error.Trim()}");
    }

    /// <summary>Runs the installer's updater on a package, in a transient unit of its own, and waits for it.</summary>
    /// <param name="packagePath">The package.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests: a cancel ends the wait, never the
    /// installer.</param>
    /// <returns>
    /// A task whose result is <see langword="null"/> where a signal ended the <c>systemd-run</c> process while the
    /// update's unit still runs, taken as the install stopping this service; else a diagnostic: the update log's last
    /// line that is not blank, <c>systemd-run</c>'s error output, or a message with its exit code, as for a unit that
    /// systemd could not start.
    /// </returns>
    /// <exception cref="InvalidOperationException">systemd-run or systemctl could not be started.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    protected override async Task<string?> RunInstaller(string packagePath, CancellationToken cancellationToken)
    {
        // systemd's file: output writes from the start without truncating
        File.Delete(_logPath);

        var unitName = $"{_installName}UpdateNow";
        var startInfo = new ProcessStartInfo {
            FileName = "systemd-run",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] {
                     $"--unit={unitName}", "--collect", "--wait", "--quiet",
                     $"--property=StandardOutput=file:{_logPath}", _updaterPath, "-packageFile", packagePath
                 })
            startInfo.ArgumentList.Add(argument);

        VhLogger.Instance.LogInformation("Installing the update. Unit: {Unit}", unitName);
        using var process = Process.Start(startInfo) ??
                            throw new InvalidOperationException("Could not run systemd-run.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).Vhc();
        await Task.WhenAll(outputTask, errorTask).Vhc();
        VhLogger.Instance.LogInformation("The update's unit ended. ExitCode: {ExitCode}", process.ExitCode);

        // killed by a signal with this service, which the install stops: the update goes on in its own unit
        if (IsEndedBySignal(process.ExitCode) && await IsUnitRunning(unitName, cancellationToken).Vhc())
            return null;

        var message = await UpdateLog.ReadLastLine(_logPath, cancellationToken).Vhc() ?? errorTask.Result.Trim();
        return string.IsNullOrEmpty(message) ? $"The updater ended with code {process.ExitCode}." : message;
    }

    private static async Task<bool> IsUnitRunning(string unitName, CancellationToken cancellationToken)
    {
        var result = await RunTool("systemctl", ["is-active", "--quiet", $"{unitName}.service"], cancellationToken)
            .Vhc();

        return result.ExitCode == 0;
    }

    // .NET reports a process a signal ended as 128 and the signal: the service's stop ends systemd-run with SIGTERM,
    // then SIGKILL, while the update's unit runs on. The unit's own end gives systemd-run its code, 143 or 137 too
    // where vhupdate passes on an install a signal ended, but only once the unit has ended: a unit still running tells
    // the two apart (IsUnitRunning). Any other code is the unit's own, as systemd's statuses for a unit it could not
    // start, from 200 (203 is EXEC)
    internal static bool IsEndedBySignal(int exitCode)
    {
        return exitCode is 128 + 15 or 128 + 9;
    }
}
