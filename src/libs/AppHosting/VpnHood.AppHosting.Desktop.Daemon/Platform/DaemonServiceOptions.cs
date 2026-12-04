namespace VpnHood.AppHosting.Desktop.Daemon.Platform;

/// <summary>
/// Provides how the service's app runs, as the <c>daemon</c> command's options ask: as the UI of a box with no screen,
/// and as its local network's gateway; a router is both.
/// </summary>
public class DaemonServiceOptions
{
    /// <summary>
    /// Gets a value indicating whether remote access is the app's own UI, as on a router with no screen
    /// (<see cref="VpnHood.AppLogic.App.AppOptions.IsRemoteAccessKept"/>); <see langword="false"/> by default.
    /// </summary>
    public bool IsRemoteAccessKept { get; init; }

    /// <summary>
    /// Gets a value indicating whether the machine is its local network's gateway, as a router, whose kill switch holds
    /// the traffic it forwards rather than its own; <see langword="false"/> by default. Linux has it; Windows refuses it.
    /// </summary>
    public bool IsGateway { get; init; }
}
