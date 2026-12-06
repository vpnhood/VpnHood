using System.CommandLine;
using System.Runtime.ExceptionServices;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Daemon.Commands;

// Remote access, the TV's pairing screen for a box with none: "on" opens the listener and prints the link that pairs a
// browser on the same network, which then drives the app as a paired phone drives a TV; "off" closes it, cutting every
// paired browser off; bare, it says which, with the link while it is on. On a box with no screen, where remote access is
// the app's own UI for the whole run and asks for a password, "reset-password" clears a forgotten one, the service
// stopped for it.
internal static class RemoteAccessCommand
{
    // Taken by every step that stops the service to change what it keeps, a router's turning its gateway on and off
    // too, whose package names the same file in the service's storage
    private const string MaintenanceLockFileName = "service-maintenance.lock";

    public static Command Create(IDesktopPlatform platform)
    {
        var valueArgument = new Argument<string?>("on|off") {
            Description = "Turn it on or off. None says which it is.",
            Arity = ArgumentArity.ZeroOrOne
        };
        valueArgument.AcceptOnlyFromAmong("on", "off");

        var resetCommand = new Command("reset-password",
            "Clear the password for remote access on a headless device. Requires administrator privileges.");
        resetCommand.SetAction((_, cancellationToken) => ResetPassword(platform, cancellationToken));

        var command = new Command("remote-access",
            "Open the app in a browser on the same network. Headless devices use a password; other devices use pairing.") {
            valueArgument,
            resetCommand
        };

        command.SetAction((parseResult, cancellationToken) => DaemonSession.Run(platform,
            (api, token) => Run(platform, api, parseResult.GetValue(valueArgument), token), cancellationToken));

        return command;
    }

    private static async Task<int> ResetPassword(IDesktopPlatform platform, CancellationToken cancellationToken)
    {
        try {
            if (!platform.IsAdministrator()) {
                await CliPrinter.Error(platform.AdministratorsOnlyMessage).Vhc();
                return 1;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var storagePath = platform.GetServiceStoragePath();
            using var maintenanceLock = storagePath != null ? TakeMaintenanceLock(storagePath) : null;
            if (storagePath == null || maintenanceLock == null) {
                await CliPrinter.Line("No remote access password is set.", cancellationToken).Vhc();
                return 0;
            }

            // said whatever the person's cancel: once the password is gone, the page is open to the network
            var isRestarted = await ClearPassword(platform, storagePath, cancellationToken).Vhc();
            await CliPrinter.Line(
                "The remote access password was cleared. Until a new one is set, anyone on this network can open the " +
                (isRestarted ? "app's page: open it now and set one." : "app's page once the service starts: set one then."),
                CancellationToken.None).Vhc();
            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            return 130;
        }
        catch (Exception ex) {
            await CliPrinter.Error(ex.Message).Vhc();
            return 1;
        }
    }

    // The maintenance lock, or null where the service has no storage yet, so it has no password to clear. Never waited
    // for: a gateway change that holds it stops and starts the service itself, and a reset in its middle would race it.
    private static FileStream? TakeMaintenanceLock(string storagePath)
    {
        var options = new FileStreamOptions {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.Write,
            Share = FileShare.None
        };

        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        try {
            return new FileStream(Path.Combine(storagePath, MaintenanceLockFileName), options);
        }
        catch (DirectoryNotFoundException) {
            return null;
        }
        catch (IOException ex) when (InstanceLockFile.IsHeld(ex)) {
            throw new InvalidOperationException(
                "Another command is changing the VPN service, such as turning a router's gateway on or off. " +
                "Try again when it ends.", ex);
        }
    }

    // Stops a running service, clears the password under the service's own lock, and starts the service again where it
    // ran and is stopped now, after a failure too, which it then reports as it was, never hidden by the restart's: a stop
    // that failed leaves it running. A restart that fails says whether the password is gone, as the old one then opens
    // the page no more, and the failure before it. True when the service ran and runs again.
    private static async Task<bool> ClearPassword(IDesktopPlatform platform, string storagePath,
        CancellationToken cancellationToken)
    {
        var instance = platform.Instance;
        var wasRunning = await instance.IsRunning(cancellationToken).Vhc();
        cancellationToken.ThrowIfCancellationRequested();

        var isStopped = false;
        var isCleared = false;
        ExceptionDispatchInfo? failure = null;
        try {
            // a time of their own, not the person's: a cancel between the stop and the start never leaves it stopped
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            if (wasRunning) {
                await StopService(instance, stopTimeout.Token).Vhc();
                isStopped = true;
            }

            // A service manager can already report "stopped" while the process is closing. A daemon started
            // directly never appears in its status. Neither may read or write the password during the reset.
            using var serviceLock = await TakeServiceLock(platform, wasRunning, stopTimeout.Token).Vhc();
            cancellationToken.ThrowIfCancellationRequested();
            RemoteAccessPassword.ClearFromStorage(storagePath);
            isCleared = true;
        }
        catch (Exception ex) {
            failure = ExceptionDispatchInfo.Capture(ex);
        }

        if (wasRunning) {
            try {
                // a stop that worked restarts it as it is; one that failed may have left it running, and a start on a
                // service whose state cannot be read is tried all the same
                if (isStopped || !await IsRunningSettled(instance).Vhc())
                    await StartService(instance).Vhc();
            }
            catch (Exception ex) {
                var before = failure != null ? $" ({failure.SourceException.Message})" : "";
                throw new InvalidOperationException(
                    (isCleared ? "The password was cleared, but" : $"The password was not cleared{before}, and") +
                    $" the VPN service did not start again: {ex.Message} {instance.NotRunningHint}",
                    failure?.SourceException ?? ex);
            }
        }

        failure?.Throw();
        return wasRunning;
    }

    // whether the service runs, asked with a time of its own; a state that cannot be read counts as stopped, so the
    // start is tried
    private static async Task<bool> IsRunningSettled(IAppInstanceController instance)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try {
            return await instance.IsRunning(timeout.Token).Vhc();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || timeout.IsCancellationRequested) {
            return false;
        }
    }

    private static async Task StopService(IAppInstanceController instance, CancellationToken cancellationToken)
    {
        try {
            if (await instance.Stop(cancellationToken).Vhc() != 0)
                throw new InvalidOperationException("Could not stop the VPN service.");

            while (await instance.IsRunning(cancellationToken).Vhc())
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).Vhc();
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested) {
            throw new TimeoutException("The VPN service did not stop in time.", ex);
        }
    }

    // its own time: once the password is gone, only the start is left to report
    private static async Task StartService(IAppInstanceController instance)
    {
        using var startTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try {
            await instance.Start(mayRegister: false, startTimeout.Token).Vhc();

            // procd has accepted the request before its process is up
            while (!await instance.IsRunning(startTimeout.Token).Vhc())
                await Task.Delay(TimeSpan.FromMilliseconds(250), startTimeout.Token).Vhc();
        }
        catch (OperationCanceledException ex) when (startTimeout.IsCancellationRequested) {
            throw new TimeoutException("It did not start in time.", ex);
        }
    }

    private static async Task<IDisposable> TakeServiceLock(IDesktopPlatform platform, bool stopRequested,
        CancellationToken cancellationToken)
    {
        while (true) {
            try {
                return platform.TakeServiceLock();
            }
            catch (AnotherInstanceIsRunningException) when (stopRequested) {
                try {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).Vhc();
                }
                catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested) {
                    throw new TimeoutException("The VPN service's process did not end in time.", ex);
                }
            }
            catch (AnotherInstanceIsRunningException ex) {
                throw new InvalidOperationException(
                    "The app runs outside its service, as a daemon started by hand: stop it, then try again.", ex);
            }
        }
    }

    private static async Task<int> Run(IDesktopPlatform platform, VpnHoodApi api, string? value,
        CancellationToken cancellationToken)
    {
        RemoteAccessState state;
        switch (value) {
            case "on":
                state = await api.App.StartRemoteAccess(cancellationToken).Vhc();
                break;

            case "off":
                await api.App.StopRemoteAccess(cancellationToken).Vhc();
                state = await api.App.GetRemoteAccess(cancellationToken).Vhc();

                // on for the whole run, as on a router, whose own UI it is: a stop changes nothing there
                if (state.IsAlwaysOn) {
                    await CliPrinter.Error("Remote access stays on here: it is on for as long as the service runs.").Vhc();
                    return 1;
                }

                break;

            default:
                state = await api.App.GetRemoteAccess(cancellationToken).Vhc();
                break;
        }

        await CliPrinter.Line($"Remote access: {(state.IsActive ? "on" : "off")}", cancellationToken).Vhc();
        if (state.IsActive && state.Urls.Count > 0) {
            await CliPrinter.Line(
                "Open this in a browser on the same network: " + string.Join(" or ", state.Urls.Select(x => x.ToString())),
                cancellationToken).Vhc();

            if (platform.GetFirewallCommand(state.Urls[0].Port) is { } firewallCommand)
                await CliPrinter.Line(
                    $"If a device cannot open it, let it through the firewall, as an administrator: {firewallCommand}",
                    cancellationToken).Vhc();
        }

        return 0;
    }
}
