using System.CommandLine;
using System.Globalization;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Daemon.Commands;

// What the app is doing, the way the window's home screen says it. The exit code carries the same
// answer for a script that would rather branch than parse: 0 connected, 3 not.
//
// --json prints the app's own AppState, untouched. Everything the UI reads is in it, so a script
// that outgrows these few lines does not outgrow the command. The updaters read its exit codes,
// connectionState and alwaysOnState.status, an earlier release's updater the next release's
// words: keep those names.
internal static class StatusCommand
{
    private const int NotConnectedExitCode = 3;

    public static Command Create(IDesktopPlatform platform)
    {
        var jsonOption = new Option<bool>("--json") {
            Description = "Print the app's full state as JSON."
        };
        var watchOption = new Option<bool>("--watch", "-w") {
            Description = "Keep printing until interrupted."
        };

        var command = new Command("status", "Show the connection state.") { jsonOption, watchOption };

        command.SetAction((parseResult, cancellationToken) => DaemonSession.Run(platform,
            (api, token) => Run(api, parseResult.GetValue(jsonOption), parseResult.GetValue(watchOption), token),
            cancellationToken));

        return command;
    }

    private static async Task<int> Run(VpnHoodApi api, bool json, bool watch, CancellationToken cancellationToken)
    {
        while (true) {
            var state = await api.App.GetState(cancellationToken).Vhc();

            if (json)
                await CliPrinter.Json(state, cancellationToken).Vhc();
            else {
                // asked only where the update's line depends on them: whether it comes by itself, and when
                var isAutomaticUpdateOn = state.UpdaterStatus?.UpdateState?.Stage is AppUpdateStage.Available
                                              or AppUpdateStage.Downloaded &&
                                          await api.App.GetAutomaticUpdate(cancellationToken).Vhc();
                var automaticUpdateTime = isAutomaticUpdateOn
                    ? await GetAutomaticUpdateTime(api, cancellationToken).Vhc()
                    : null;

                await CliPrinter.Fields(Describe(state, isAutomaticUpdateOn, automaticUpdateTime), cancellationToken)
                    .Vhc();
            }

            if (!watch)
                return state.ConnectionState is AppConnectionState.Connected or AppConnectionState.Unstable
                    ? 0
                    : NotConnectedExitCode;

            await CliPrinter.Line(string.Empty, cancellationToken).Vhc();
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).Vhc();
        }
    }

    private static async Task<TimeOnly?> GetAutomaticUpdateTime(VpnHoodApi api, CancellationToken cancellationToken)
    {
        var info = await api.App.GetInfo(cancellationToken).Vhc();
        return info.Descriptor.AutomaticUpdateTime;
    }

    private static IReadOnlyList<(string, string)> Describe(AppState state, bool isAutomaticUpdateOn,
        TimeOnly? automaticUpdateTime)
    {
        var fields = new List<(string, string)> {
            ("State", StateText(state.ConnectionState)),
            ("Profile", state.VpnProfile?.VpnProfileName ?? "-"),
            ("Location", state.ServerLocationInfo?.ServerLocation ?? "-"),
            ("Protocol", state.ChannelProtocol.ToString())
        };

        var sessionStatus = state.SessionStatus;
        if (sessionStatus != null) {
            fields.Add(("Received", CliPrinter.Bytes(sessionStatus.SessionTraffic.Received)));
            fields.Add(("Sent", CliPrinter.Bytes(sessionStatus.SessionTraffic.Sent)));
            fields.Add(("Speed down", $"{CliPrinter.Bytes(sessionStatus.Speed.Received)}/s"));
            fields.Add(("Speed up", $"{CliPrinter.Bytes(sessionStatus.Speed.Sent)}/s"));
        }

        fields.Add(("Country", state.ClientCountryCode is { } countryCode ? new RegionInfo(countryCode).EnglishName : "-"));

        if (state.LastError != null)
            fields.Add(("Last error", state.LastError.Message));

        if (state.AlwaysOnState != null)
            fields.Add(("Always on", Describe(state.AlwaysOnState)));

        if (state.IsKillSwitchBlocking)
            fields.Add(("Kill switch", "blocking the internet"));

        if (Describe(state.UpdaterStatus, isAutomaticUpdateOn, automaticUpdateTime) is { } update)
            fields.Add(("Update", update));

        return fields;
    }

    // The window's words for each state (Strings.ConnectionStateText), in English as every line here is: the
    // command reads no word files. --json keeps the app's own names, which the updaters compare with "None".
    internal static string StateText(AppConnectionState connectionState)
    {
        return connectionState switch {
            AppConnectionState.None => "Disconnected",
            AppConnectionState.Initializing => "Initializing",
            AppConnectionState.WaitingForVpnPermission => "Initializing", // the window's word: the OS's prompt covers it
            AppConnectionState.Waiting => "Waiting",
            AppConnectionState.WaitingForAd => "Loading ad",
            AppConnectionState.Diagnosing => "Diagnosing",
            AppConnectionState.ValidatingProxies => "Validating proxies",
            AppConnectionState.FindingReachableServer => "Finding network",
            AppConnectionState.FindingBestServer => "Finding best server",
            AppConnectionState.Connecting => "Connecting",
            AppConnectionState.Connected => "Connected",
            AppConnectionState.Unstable => "Unstable",
            AppConnectionState.Disconnecting => "Disconnecting",
            AppConnectionState.Updating => "Updating",
            _ => connectionState.ToString()
        };
    }

    // The newer version and how far its update has come, as the window's notice shows it; null with none. The install
    // itself is the state's Updating too. The version is the one the service's own check of the feed found - after a
    // connect or a window's start, at most once a day - so a release the updater downloaded before that check shows
    // only after it. Where the automatic update has a time of its own, its run there downloads the release too.
    internal static string? Describe(AppUpdaterStatus? updaterStatus, bool isAutomaticUpdateOn,
        TimeOnly? automaticUpdateTime)
    {
        // an app whose updater has no part in the notice still knows the feed's newer version
        if (updaterStatus?.UpdateState is not { } update)
            return updaterStatus is
                { VersionStatus: VersionStatus.Old or VersionStatus.Deprecated, PublishInfo: { } info }
                ? $"{info.Version} available"
                : null;

        return update.Stage switch {
            AppUpdateStage.Available when !isAutomaticUpdateOn =>
                $"{update.Version} available; automatic updates are off",
            AppUpdateStage.Available when automaticUpdateTime is { } time =>
                $"{update.Version} available, installs around {time:t}",
            AppUpdateStage.Available => $"{update.Version} available",
            AppUpdateStage.Downloading => update.TotalBytes is { } total and > 0
                ? $"downloading {update.Version}: {update.DownloadedBytes * 100 / total}%"
                : $"downloading {update.Version}: {CliPrinter.Bytes(update.DownloadedBytes)}",
            AppUpdateStage.Downloaded when !isAutomaticUpdateOn =>
                $"{update.Version} downloaded; automatic updates are off",
            AppUpdateStage.Downloaded when automaticUpdateTime is { } time =>
                $"{update.Version} downloaded, installs around {time:t} or once the VPN is disconnected",
            AppUpdateStage.Downloaded => $"{update.Version} downloaded, installs while the VPN is disconnected",
            AppUpdateStage.Installing => $"installing {update.Version}",
            AppUpdateStage.Failed => $"updating to {update.Version} failed: {update.ErrorMessage}",
            _ => null
        };
    }

    // why it waits and until when, or why it stopped; a person's connect starts it again either way
    private static string Describe(AlwaysOnState alwaysOnState)
    {
        return alwaysOnState.Status switch {
            AlwaysOnStatus.Waiting =>
                $"waiting until {alwaysOnState.RetryTime?.ToLocalTime():T}: {alwaysOnState.Error?.Message}",
            AlwaysOnStatus.Stopped when alwaysOnState.Error is null => "stopped until the next connect or reboot",
            AlwaysOnStatus.Stopped => $"stopped until the next connect: {alwaysOnState.Error.Message}",
            _ => alwaysOnState.Status.ToString().ToLowerInvariant()
        };
    }
}
