using System.Diagnostics;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Desktop.Daemon.Updaters;
using VpnHood.AppHosting.Desktop.Linux.Utils;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.Linux;

/// <summary>
/// Provides the app's update on OpenWrt, for the router's package: it hands the package to the package's own updater,
/// vhupdate, which is the automatic update too, and installs through apk.
/// </summary>
/// <remarks>
/// Cron runs vhupdate each night, which installs a newer version though the VPN is in use, and connects it again after;
/// Automatic Updates turns its runs into nothing, by a file beside it, which an upgrade keeps. The runs here are started
/// apart from the service, which an install stops: the notice's Install's output goes to <c>update.log</c> in the
/// storage folder, the others' to the system log. A download leaves the flash room for its install, as apk writes the
/// new files beside the old ones before it replaces them.
/// </remarks>
public sealed class OpenWrtAppUpdaterProvider : DesktopAppUpdaterProvider
{
    // what an install leaves free on the flash, beyond what apk takes, as vhupdate's reserveKb
    private const long ReserveBytes = 16 * 1024 * 1024;

    // the hour of cron's line, as vhupdate's schedule writes it
    private static readonly TimeOnly NightRunTime = new(4, 0);

    private readonly string _updaterPath;
    private readonly string _offPath;
    private readonly string _appFolderPath;
    private readonly string _logPath;
    private readonly string _logTag;

    private OpenWrtAppUpdaterProvider(string installPath, string storagePath, Uri updateInfoUrl, Version appVersion)
        : base(Path.Combine(storagePath, "updates"), Path.Combine(installPath, MissedFileName), updateInfoUrl, appVersion)
    {
        _updaterPath = Path.Combine(installPath, UpdaterName);
        _offPath = Path.Combine(installPath, "update.off");
        _appFolderPath = Path.Combine(installPath, "bin");
        _logPath = Path.Combine(storagePath, "update.log");
        _logTag = $"{Path.GetFileName(installPath)}-update";
    }

    // The updater of the router's package that holds the app's storage folder, /opt/<package>/storage: one is there where
    // the storage folder's parent holds a publish.json that names the feed vhupdate reads too; a package built with no
    // feed has none. LinuxAppUpdaterFactory's, on OpenWrt.
    internal static OpenWrtAppUpdaterProvider? TryCreate(AppOptionsContext context)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(context.StoragePath)) is not { } installPath ||
            ReadUpdateInfoUrl(Path.Combine(installPath, "publish.json")) is not { } updateInfoUrl)
            return null;

        return new OpenWrtAppUpdaterProvider(installPath, context.StoragePath, updateInfoUrl, context.AppVersion);
    }

    /// <inheritdoc/>
    /// <remarks>It is 4:00, by the router's clock: cron's run, at a minute drawn at install.</remarks>
    public override TimeOnly? AutomaticUpdateTime => NightRunTime;

    /// <summary>Gets whether cron's runs of the updater install, as the package left them or the person set them.</summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. It is not read.</param>
    /// <returns>A task whose result is <see langword="true"/> where there is no <c>update.off</c> beside the updater.</returns>
    public override Task<bool> IsAutomaticUpdateOn(CancellationToken cancellationToken)
    {
        return Task.FromResult(!File.Exists(_offPath));
    }

    /// <summary>Turns cron's runs of the updater on or off, by <c>update.off</c> beside it.</summary>
    /// <param name="isOn"><see langword="true"/> to turn them on.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="IOException">The file could not be written or deleted.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public override async Task SetAutomaticUpdate(bool isOn, CancellationToken cancellationToken)
    {
        if (isOn)
            File.Delete(_offPath);
        else
            await File.WriteAllTextAsync(_offPath, string.Empty, cancellationToken).Vhc();
    }

    /// <summary>
    /// Starts a run of the updater now, apart from the service, which installs only while the VPN is idle; its output
    /// goes to the system log.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. It is not read: the run is started
    /// at once, and goes on by itself.</param>
    /// <returns>A task that completes once the run has started.</returns>
    /// <exception cref="InvalidOperationException">The run could not be started.</exception>
    protected override Task RunUpdater(CancellationToken cancellationToken)
    {
        // the run logs itself and ends by itself; the runtime reaps it. Not cron's night run: this one comes at a
        // connect, which its install would drop
        using var process = StartApart("exec </dev/null >/dev/null 2>&1; \"$@\" 2>&1 | logger -t \"$0\"",
            [_logTag, _updaterPath, "-waitForIdle"]);
        return Task.CompletedTask;
    }

    /// <summary>Runs the updater on a package, apart from the service, and waits for it.</summary>
    /// <param name="packagePath">The package.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests: a cancel ends the wait, never the
    /// updater.</param>
    /// <returns>
    /// A task that never completes where the install goes on: its upgrade stops this service, which ends the wait. Else
    /// its result is why it installed nothing: the update log's last line that is not blank, or a message with the
    /// updater's exit code.
    /// </returns>
    /// <exception cref="InvalidOperationException">The updater could not be started.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    protected override async Task<string?> RunInstaller(string packagePath, CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Installing the update. Package: {Package}", Path.GetFileName(packagePath));
        using var process = StartApart("exec \"$@\" </dev/null >\"$0\" 2>&1",
            [_logPath, _updaterPath, "-packageFile", packagePath]);
        await process.WaitForExitAsync(cancellationToken).Vhc();
        VhLogger.Instance.LogInformation("The updater ended. ExitCode: {ExitCode}", process.ExitCode);

        // an upgrade stops this service before the updater can end, so one that ended well and left it running replaced
        // nothing, as apk with the version installed already
        if (process.ExitCode == 0)
            return "The updater ended without replacing this version.";

        var message = await UpdateLog.ReadLastLine(_logPath, cancellationToken).Vhc();
        return string.IsNullOrEmpty(message) ? $"The updater ended with code {process.ExitCode}." : message;
    }

    /// <inheritdoc/>
    /// <remarks>It is the app's files, as the new ones take about as much, and a reserve the flash keeps.</remarks>
    protected override long GetInstallRoomBytes()
    {
        var appBytes = new DirectoryInfo(_appFolderPath)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Sum(file => file.Length);
        return appBytes + ReserveBytes;
    }

    // A shell command in a session of its own, which outlives the service an install stops; procd stops only the
    // service's own process. The command's arguments are its $0 and on.
    private static Process StartApart(string command, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo { FileName = "setsid", UseShellExecute = false };
        foreach (var argument in new[] { "/bin/sh", "-c", command }.Concat(arguments))
            startInfo.ArgumentList.Add(argument);

        return Process.Start(startInfo) ?? throw new InvalidOperationException("Could not run setsid.");
    }
}
