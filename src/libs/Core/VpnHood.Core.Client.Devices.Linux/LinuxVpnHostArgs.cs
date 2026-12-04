namespace VpnHood.Core.Client.Devices.Linux;

/// <summary>
/// Represents the VPN host's command line, which the daemon writes and the VPN host reads (<c>LinuxVpnHost</c>).
/// </summary>
public sealed class LinuxVpnHostArgs
{
    private const string StorageOption = "--storage";
    private const string GatewayOption = "--gateway";

    /// <summary>Gets the command line's usage: <c>--storage &lt;folder&gt; [--gateway]</c>.</summary>
    public static string Usage => $"{StorageOption} <folder> [{GatewayOption}]";

    /// <summary>Gets the app's storage: the kill switch's owner, with the VPN service's folder under it.</summary>
    public required string StorageFolder { get; init; }

    /// <summary>
    /// Gets a value indicating whether the machine is its local network's gateway, whose kill switch holds what it
    /// forwards (<see cref="LinuxVpnKillSwitch.IsGateway"/>); <see langword="false"/> by default.
    /// </summary>
    public bool IsGateway { get; init; }

    /// <summary>Writes the command line's arguments.</summary>
    /// <returns>The arguments.</returns>
    internal IReadOnlyList<string> ToArgs()
    {
        return IsGateway
            ? [StorageOption, StorageFolder, GatewayOption]
            : [StorageOption, StorageFolder];
    }

    /// <summary>Reads a command line.</summary>
    /// <param name="args">The arguments.</param>
    /// <returns>
    /// The command line, or <see langword="null"/> where the arguments are not <c>--storage</c> and a folder, with
    /// <c>--gateway</c> or alone; a blank folder, or one that starts as an option does, is none.
    /// </returns>
    public static LinuxVpnHostArgs? TryParse(IReadOnlyList<string> args)
    {
        return args switch {
            [StorageOption, var storageFolder] when IsFolder(storageFolder) =>
                new LinuxVpnHostArgs { StorageFolder = storageFolder },
            [StorageOption, var storageFolder, GatewayOption] when IsFolder(storageFolder) =>
                new LinuxVpnHostArgs { StorageFolder = storageFolder, IsGateway = true },
            _ => null
        };
    }

    // a folder, not an option left where the folder goes, as "--storage --gateway"
    private static bool IsFolder(string value)
    {
        return !string.IsNullOrWhiteSpace(value) && !value.StartsWith('-');
    }
}
