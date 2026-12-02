using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.Net.VpnAdapters.LinuxTun;

// A tun as sysfs shows it: its name, the tag its creator wrote as its alias, and whether a
// process holds it open. The tun driver keeps the carrier up exactly while a queue is attached, so
// carrier 1 is a tun in use and 0 one that no process holds - a leftover. A tun that is down
// reports no carrier at all, so whether a process holds it is not known (IsDown): another app's is
// never deleted, while this app's own, which its single-instance lock proves free, is.
internal sealed record LinuxTunInfo(string Name, string Alias, bool IsHeld, bool IsDown)
{
    private const string NetFolder = "/sys/class/net";

    public static bool InterfaceExists(string name)
    {
        return Directory.Exists(Path.Combine(NetFolder, name));
    }

    // Null when no interface has the name, or when the one that has it is not a tun.
    public static async Task<LinuxTunInfo?> Find(string name, CancellationToken cancellationToken)
    {
        var folder = Path.Combine(NetFolder, name);
        if (!File.Exists(Path.Combine(folder, "tun_flags")))
            return null;

        var carrier = await TryReadCarrier(folder, cancellationToken).Vhc();
        var alias = await ReadAlias(folder, cancellationToken).Vhc();
        return new LinuxTunInfo(name, alias, IsHeld: carrier is not (null or "0"), IsDown: carrier is null);
    }

    // The entries are links into /sys/devices, so they are listed as entries, not as folders.
    public static async Task<IReadOnlyList<LinuxTunInfo>> List(CancellationToken cancellationToken)
    {
        var tuns = new List<LinuxTunInfo>();
        foreach (var path in Directory.EnumerateFileSystemEntries(NetFolder))
            if (await Find(Path.GetFileName(path), cancellationToken).Vhc() is { } tun)
                tuns.Add(tun);

        return tuns;
    }

    private static async Task<string> ReadAlias(string folder, CancellationToken cancellationToken)
    {
        var aliasFile = Path.Combine(folder, "ifalias");
        return File.Exists(aliasFile)
            ? (await File.ReadAllTextAsync(aliasFile, cancellationToken).Vhc()).Trim()
            : "";
    }

    // Null when the tun is down (EINVAL), or gone since it was listed.
    private static async Task<string?> TryReadCarrier(string folder, CancellationToken cancellationToken)
    {
        try {
            var carrier = await File.ReadAllTextAsync(Path.Combine(folder, "carrier"), cancellationToken).Vhc();
            return carrier.Trim();
        }
        catch (IOException) {
            return null;
        }
    }
}
