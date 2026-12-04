namespace VpnHood.AppLogic.App.Linux;

// Where VpnHoodLinuxApp keeps things, and what the daemon's options ask of it, which its host decides by how it runs
// the app - the service, or a debugger's run - rather than the head. Named, as paths of one type are easily passed in
// each other's place.
/// <summary>
/// Represents where <see cref="VpnHoodLinuxApp"/> keeps things, and what the daemon's options ask of it, which its host
/// decides by how it runs the app: the service, or a debugger's run.
/// </summary>
public class VpnHoodLinuxAppPaths
{
    // The app's storage: the daemon's folder beside its versions, or a debugger's run's own.
    /// <summary>Gets the app's storage: the daemon's folder beside its versions, or a debugger's run's own.</summary>
    public required string StoragePath { get; init; }

    // Where the single-instance lock lives (InstanceLockFile): the service's folder under /run, which only root may
    // write, so nobody takes the lock first, or a debugger's run's own storage. Not an abstract socket name, which
    // anyone may take first.
    /// <summary>Gets where the single-instance lock lives: the service's folder under <c>/run</c>, which only root may write, or a debugger's run's own storage.</summary>
    public required string LockFolderPath { get; init; }

    // The install's way out of the kill switch's block (AppOptions.KillSwitchOffScriptPath), which the host knows;
    // null outside an install.
    /// <summary>Gets the install's script that lifts the kill switch's block, or <see langword="null"/> outside an install.</summary>
    public string? KillSwitchOffScriptPath { get; init; }

    // The VPN host the daemon starts at each connect, the VPN service's process (LinuxVpnHost): the service's and a
    // debugger's run's alike.
    /// <summary>Gets the VPN host the daemon starts at each connect: the VPN service's process.</summary>
    public required string VpnHostPath { get; init; }

    // The daemon's --remote-access: the page is the app's UI from its start, on a box with no screen.
    /// <summary>
    /// Gets a value indicating whether remote access is the app's own UI from its start, as on a router with no screen
    /// (<see cref="AppOptions.IsRemoteAccessKept"/>); <see langword="false"/> by default, which leaves the head's choice.
    /// </summary>
    public bool IsRemoteAccessKept { get; init; }

    // The daemon's --gateway: the kill switch holds what the machine forwards, not its own traffic.
    /// <summary>
    /// Gets a value indicating whether the machine is its local network's gateway, as a router, whose kill switch holds
    /// the traffic it forwards (<see cref="VpnHood.Core.Client.Devices.Linux.LinuxVpnKillSwitch.IsGateway"/>);
    /// <see langword="false"/> by default.
    /// </summary>
    public bool IsGateway { get; init; }
}
