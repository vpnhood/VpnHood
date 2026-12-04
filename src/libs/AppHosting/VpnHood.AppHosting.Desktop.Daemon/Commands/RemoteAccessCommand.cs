using System.CommandLine;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppHosting.Desktop.Daemon.Platform;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Daemon.Commands;

// Remote access, the TV's pairing screen for a box with none, as a router: "on" opens the listener and prints the link
// that pairs a browser on the same network, which then drives the app as a paired phone drives a TV; "off" closes it,
// cutting every paired browser off; bare, it says which, with the link while it is on.
internal static class RemoteAccessCommand
{
    public static Command Create(IDesktopPlatform platform)
    {
        var valueArgument = new Argument<string?>("on|off") {
            Description = "Turn it on or off. None says which it is.",
            Arity = ArgumentArity.ZeroOrOne
        };
        valueArgument.AcceptOnlyFromAmong("on", "off");

        var command = new Command("remote-access",
            "Let a browser on this network pair with the app and drive it, as a phone drives a TV.") { valueArgument };

        command.SetAction((parseResult, cancellationToken) => DaemonSession.Run(platform,
            (api, token) => Run(platform, api, parseResult.GetValue(valueArgument), token), cancellationToken));

        return command;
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
