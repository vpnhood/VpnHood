using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.LinuxTun;

namespace VpnHood.Core.Client.Devices.Linux;

/// <summary>
/// Represents the kill switch's block on Linux: an nftables table of ours for both IP versions (<c>inet</c>), replaced
/// whole by one <c>nft -f</c>, a transaction with no gap.
/// </summary>
/// <param name="owner">The app's storage folder, which names the app whose block it is and an update keeps.</param>
/// <remarks>
/// <para>
/// nft, not iptables, for one table over both IP versions, one transaction, and sets for the ranges. It sits beside
/// ufw's, firewalld's and Docker's tables, and a drop in any table wins, so ours only adds drops. The output chain lets
/// out the tunnel's interface by name (first, so a tunnel packet costs one compare, and a name matches a tun made
/// later), loopback, the service by its cgroup, DHCP and NDP, and an out-of-tunnel plan's resolvers; then it blocks
/// DNS, a LAN router's too; then it lets out the device-level split and blocks the rest. DNS that NAT has sent
/// elsewhere, as the VPN adapter's redirect of a rootless container's lookups to the VPN's server, goes on to the
/// postrouting chain, which lets it out by the tunnel or loopback, or to an out-of-tunnel plan's resolvers, alone: in
/// the output hook it still names its first route's interface. The kernel runs the table for every outbound packet
/// while the switch is on, a cost accepted for the switch: eBPF hooks at connect would be more work and miss
/// unconnected UDP.
/// </para>
/// <para>
/// A blocked TCP connect is reset, so it fails at once: of a dropped SYN the kernel only sends another, and the app
/// hangs till its own timeout (seen on Ubuntu 26.04); a dropped UDP send fails at once (EPERM). The forward chain does
/// the same for forwarded traffic (Docker, libvirt), which would otherwise go around it; its DNS rules too, or a
/// container's lookups reach the LAN's router (seen with Docker on Ubuntu 26.04).
/// </para>
/// <para>
/// The kernel keeps the table through a crash, not a reboot, so a block also goes to a file that its own boot unit, or
/// on OpenWrt its own boot script, loads before the network comes up; with neither systemd nor procd, the block does not
/// outlast a reboot. That copy leaves the service's rule out: nft resolves a cgroup when it loads the rule, and the
/// service's is not there yet; the service is let out again at its next block. The names are the SDK's, so every app
/// built on VpnHood shares the one block; the table's comment names the app whose block it is. It needs root: the
/// service.
/// </para>
/// <para>
/// A gateway's block (<see cref="IsGateway"/>) holds its network rather than itself: the forward chain is the same, and
/// the output chain holds only the network resolver's lookups, which would otherwise leave for the devices behind it.
/// </para>
/// </remarks>
public sealed class LinuxVpnKillSwitch(string owner) : IVpnKillSwitch
{
    private const string BootUnitName = "vpnhood-kill-switch.service";
    private static readonly string BootUnitPath = Path.Combine("/etc/systemd/system", BootUnitName);
    private const string BootScriptPath = "/etc/init.d/vpnhood-kill-switch";
    private const string BootScriptLinkPath = "/etc/rc.d/S19vpnhood-kill-switch"; // its enable's
    private static readonly string[] NftPaths = ["/usr/sbin/nft", "/sbin/nft", "/usr/bin/nft", "/bin/nft"];

    // The network's resolver on a gateway, which looks names up for the devices behind it: OpenWrt's dnsmasq, under a
    // user of its own. A gateway without that user has none to hold; its devices' own lookups are forwarded traffic.
    private const string LanResolverUserName = "dnsmasq";

    // DNS that NAT sent elsewhere after its first route, as the VPN adapter's redirect of a rootless container's lookup
    // to the VPN's server. The output hook still names that route's interface, by which the output chain dropped the
    // redirect's lookups and let out DNS that NAT moved off the tunnel: it is judged where it leaves, in postrouting.
    // By the port it was sent to and by the one NAT gave it (AppendNatDnsRules), as a NAT between port 53 and another
    // leaves it DNS
    private const string NatDnsMatch = "meta l4proto { tcp, udp } ct direction original ct status dnat";

    private static readonly bool IsSystemd = Directory.Exists("/run/systemd/system");
    private static readonly bool IsProcd = !IsSystemd && File.Exists("/sbin/procd");

    private readonly AsyncLock _lock = new();

    // a table's comment is short, so the owner goes in as a hash; a test writes a block's copy with it
    internal string OwnerTag { get; } =
        "app " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner)))[..16];

    // The block's table and folders; a test's own touch no block of the machine's. Not the boot unit or script, which
    // Block writes and points at the boot copy: a test with folders of its own calls no Block. OpenWrt's /var is in
    // memory, so its boot copy is kept in /etc
    internal string TableName { get; init; } = "vpnhood_kill_switch";
    internal string RunFolder { get; init; } = "/run/vpnhood-kill-switch";
    internal string BootFolder { get; init; } = IsProcd ? "/etc/vpnhood-kill-switch" : "/var/lib/vpnhood-kill-switch";

    // the user whose lookups a gateway's block holds, where there is one; a test names its own
    internal string? LanResolverUser { get; init; } = FindUser(LanResolverUserName);

    /// <summary>
    /// Gets a value indicating whether the machine is its local network's gateway, as a router: its block then holds what
    /// it forwards, and of its own traffic only the network resolver's lookups, so it still serves its network (DHCP, DNS
    /// answers, its pages) and keeps its clock and its packages; <see langword="false"/> by default.
    /// </summary>
    public bool IsGateway { get; init; }
    // the process's own: the service and the VPN host both change the block, and one's file must not be the other's
    private string ApplyFilePath => Path.Combine(RunFolder, $"apply.{Environment.ProcessId}.nft");
    private string BootFilePath => Path.Combine(BootFolder, "block.nft");

    /// <inheritdoc/>
    /// <remarks>
    /// Without root, it cannot read the table and answers <see langword="false"/>. It answers by the table the kernel
    /// runs alone: where only the boot copy is left, as after a reboot before the boot unit has loaded it, or with no
    /// systemd to load it, it answers <see langword="false"/>, as no filtering runs.
    /// </remarks>
    public async Task<bool> IsBlocking(CancellationToken cancellationToken)
    {
        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        return await GetOwnerTag(includeBootCopy: false, cancellationToken).Vhc() == OwnerTag;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It also writes the block's boot copy and, where systemd runs and it is missing, the boot unit that loads it.
    /// </remarks>
    /// <exception cref="NotSupportedException">
    /// nftables (<c>nft</c>) is not installed, or the service is in no cgroup v2 group of its own, which a gateway does
    /// not need.
    /// </exception>
    /// <exception cref="System.Runtime.InteropServices.ExternalException">
    /// <c>nft</c> refused the table, or <c>systemctl</c> the boot unit, or OpenWrt the boot script.
    /// </exception>
    public async Task Block(VpnKillSwitchRules rules, CancellationToken cancellationToken)
    {
        var nftPath = FindNft() ??
                      throw new NotSupportedException("The kill switch needs nftables (nft), which is not installed.");
        var cgroupPath = IsGateway ? null : await GetCgroupPath(cancellationToken).Vhc();
        var tunName = LinuxTunVpnAdapter.GetValidAdapterName(rules.AdapterName);

        if (IsGateway && LanResolverUser == null)
            VhLogger.Instance.LogWarning(
                "This gateway has no {LanResolverUser} user, so its kill switch holds no LAN resolver's lookups.",
                LanResolverUserName);

        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        await ApplyRuleset(nftPath, CreateRuleset(rules, tunName, cgroupPath), cancellationToken).Vhc();

        // not written again unchanged: OpenWrt keeps it on its flash
        var bootRuleset = CreateRuleset(rules, tunName, cgroupPath: null);
        FileUtils.CreateOwnerOnlyDirectory(BootFolder);
        if (!File.Exists(BootFilePath) ||
            await File.ReadAllTextAsync(BootFilePath, cancellationToken).Vhc() != bootRuleset)
            await FileUtils.WriteAllTextAtomicAsync(BootFilePath, bootRuleset, cancellationToken).Vhc();

        await EnsureBootLoad(nftPath, cancellationToken).Vhc();

        VhLogger.Instance.LogInformation(
            "The kill switch's block is up. Tunnel: {Tunnel}, PassIpRanges: {PassIpRanges}, Cgroup: {Cgroup}, " +
            "Gateway: {IsGateway}, LanResolverUser: {LanResolverUser}",
            tunName, rules.PassIpRanges.Count, cgroupPath, IsGateway, IsGateway ? LanResolverUser : null);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It removes the table and its boot copy. Without root, it does nothing: a process of a person's could not have
    /// put a block up.
    /// </remarks>
    public async Task Unblock(bool anyApp, CancellationToken cancellationToken)
    {
        // only root reads or changes it, and a block a process of a person's could not have put up is no
        // block of its own: nothing to lift
        if (!Environment.IsPrivilegedProcess)
            return;

        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        var ownerTag = await GetOwnerTag(includeBootCopy: true, cancellationToken).Vhc();
        if (ownerTag == null || (!anyApp && ownerTag != OwnerTag))
            return;

        if (FindNft() is { } nftPath)
            await ApplyRuleset(nftPath, $"table inet {TableName}\ndelete table inet {TableName}\n", cancellationToken)
                .Vhc();

        File.Delete(BootFilePath);
        VhLogger.Instance.LogInformation("The kill switch's block is lifted. Its app: {Owner}",
            ownerTag == OwnerTag ? "this" : "another");
    }

    // One nft transaction, from a file of this process's own, which goes once applied. Under the lock.
    private async Task ApplyRuleset(string nftPath, string ruleset, CancellationToken cancellationToken)
    {
        FileUtils.CreateOwnerOnlyDirectory(RunFolder);
        await FileUtils.WriteAllTextAtomicAsync(ApplyFilePath, ruleset, cancellationToken).Vhc();
        try {
            await OsUtils.ExecuteCommandAsync(nftPath, $"-f {ApplyFilePath}", cancellationToken).Vhc();
        }
        finally {
            File.Delete(ApplyFilePath);
        }
    }

    // The tag of the app whose block is up, or null where none is: the kernel's table, or, for a lift, after a reboot
    // whose boot unit has not loaded it, the boot copy, which the lift deletes too.
    private async Task<string?> GetOwnerTag(bool includeBootCopy, CancellationToken cancellationToken)
    {
        if (!Environment.IsPrivilegedProcess)
            return null;

        var ruleset = await ReadTable(cancellationToken).Vhc();
        if (ruleset == null && includeBootCopy && File.Exists(BootFilePath))
            ruleset = await File.ReadAllTextAsync(BootFilePath, cancellationToken).Vhc();

        if (ruleset == null)
            return null;

        var match = Regex.Match(ruleset, "comment \"(app [0-9a-f]+)\"");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private async Task<string?> ReadTable(CancellationToken cancellationToken)
    {
        if (FindNft() is not { } nftPath)
            return null;

        var tables = await OsUtils.ExecuteCommandAsync(nftPath, "list tables", cancellationToken).Vhc();
        if (tables.Split('\n').All(x => x.Trim() != $"table inet {TableName}"))
            return null;

        return await OsUtils.ExecuteCommandAsync(nftPath, $"list table inet {TableName}", cancellationToken).Vhc();
    }

    // What the table holds; the old one goes in the same transaction, which a missing one does not fail.
    internal string CreateRuleset(VpnKillSwitchRules rules, string tunName, string? cgroupPath)
    {
        var passV4 = rules.PassIpRanges.Where(x => x.AddressFamily == AddressFamily.InterNetwork).ToArray();
        var passV6 = rules.PassIpRanges.Where(x => x.AddressFamily == AddressFamily.InterNetworkV6).ToArray();
        var dnsV4 = rules.DnsServers.Where(x => x.AddressFamily == AddressFamily.InterNetwork).ToArray();
        var dnsV6 = rules.DnsServers.Where(x => x.AddressFamily == AddressFamily.InterNetworkV6).ToArray();

        var builder = new StringBuilder();
        builder.Append($"table inet {TableName}\n");
        builder.Append($"delete table inet {TableName}\n");
        builder.Append($"table inet {TableName} {{\n");
        builder.Append($"  comment \"{OwnerTag}\"\n");
        AppendSet(builder, "pass_v4", "ipv4_addr", passV4.Select(FormatRange));
        AppendSet(builder, "pass_v6", "ipv6_addr", passV6.Select(FormatRange));
        AppendSet(builder, "dns_v4", "ipv4_addr", dnsV4.Select(x => x.ToString()));
        AppendSet(builder, "dns_v6", "ipv6_addr", dnsV6.Select(x => x.ToString()));

        builder.Append("  chain output {\n");
        builder.Append("    type filter hook output priority filter; policy accept;\n");
        builder.Append($"    oifname \"{tunName}\" accept\n");
        builder.Append("    oifname \"lo\" accept\n");
        if (IsGateway)
            AppendLanResolverRules(builder, dnsV4.Length > 0, dnsV6.Length > 0);
        else
            AppendDeviceRules(builder, cgroupPath, passV4.Length > 0, passV6.Length > 0, dnsV4.Length > 0,
                dnsV6.Length > 0);
        builder.Append("  }\n");

        builder.Append("  chain forward {\n");
        builder.Append("    type filter hook forward priority filter; policy accept;\n");
        builder.Append($"    oifname \"{tunName}\" accept\n");
        builder.Append($"    iifname \"{tunName}\" accept\n");
        AppendDnsRules(builder, dnsV4.Length > 0, dnsV6.Length > 0);
        AppendPassRules(builder, passV4.Length > 0, passV6.Length > 0);
        AppendReplyRules(builder, passV4.Length > 0, passV6.Length > 0, dnsV4.Length > 0, dnsV6.Length > 0);
        AppendBlockRules(builder);
        builder.Append("  }\n");

        if (!IsGateway) {
            builder.Append("  chain postrouting {\n");
            builder.Append("    type filter hook postrouting priority filter; policy accept;\n");
            builder.Append($"    oifname \"{tunName}\" accept\n");
            builder.Append("    oifname \"lo\" accept\n");

            // an out-of-tunnel plan's resolvers, where the VPN adapter's redirect sends a container's lookup too
            AppendDnsAccepts(builder, dnsV4.Length > 0, dnsV6.Length > 0);
            AppendNatDnsRules(builder, "drop");
            builder.Append("  }\n");
        }

        builder.Append("}\n");
        return builder.ToString();
    }

    // the device's own traffic, the whole of it but the tunnel, the service and what it needs to stay on its network
    private static void AppendDeviceRules(StringBuilder builder, string? cgroupPath, bool hasPassV4, bool hasPassV6,
        bool hasDnsV4, bool hasDnsV6)
    {
        if (cgroupPath != null)
            builder.Append($"    socket cgroupv2 level {cgroupPath.Split('/').Length} \"{cgroupPath}\" accept\n");
        builder.Append("    udp sport 68 udp dport 67 accept\n");
        builder.Append("    udp sport 546 udp dport 547 accept\n");
        builder.Append("    icmpv6 type { nd-router-solicit, nd-router-advert, nd-neighbor-solicit, " +
                       "nd-neighbor-advert, nd-redirect } accept\n");
        AppendNatDnsRules(builder, "accept");
        AppendDnsRules(builder, hasDnsV4, hasDnsV6);
        AppendPassRules(builder, hasPassV4, hasPassV6);
        AppendBlockRules(builder);
    }

    private static void AppendNatDnsRules(StringBuilder builder, string verdict)
    {
        builder.Append($"    {NatDnsMatch} ct original proto-dst 53 {verdict}\n");
        builder.Append($"    {NatDnsMatch} ct reply proto-src 53 {verdict}\n");
    }

    // A gateway's own traffic goes, as it serves its network and needs its clock and its packages; only the network
    // resolver's lookups are held, which it makes for the devices behind it. Not every user but root: the clock's
    // daemon looks its servers up as a user of its own, and a router without a clock needs it before any TLS works
    private void AppendLanResolverRules(StringBuilder builder, bool hasDnsV4, bool hasDnsV6)
    {
        if (LanResolverUser != null)
            AppendDnsRules(builder, hasDnsV4, hasDnsV6, $"meta skuid \"{LanResolverUser}\" ");
    }

    private static void AppendSet(StringBuilder builder, string name, string type, IEnumerable<string> elements)
    {
        var list = elements.ToArray();
        if (list.Length == 0)
            return;

        builder.Append($"  set {name} {{\n");
        builder.Append($"    type {type}; flags interval; auto-merge;\n");
        builder.Append($"    elements = {{ {string.Join(", ", list)} }}\n");
        builder.Append("  }\n");
    }

    // DNS outside the tunnel only to an out-of-tunnel plan's resolvers, never to a LAN router, which would otherwise
    // learn every name; ahead of the split, which holds the LAN. Of the traffic that matches the first, where it is given
    private static void AppendDnsRules(StringBuilder builder, bool hasV4, bool hasV6, string match = "")
    {
        AppendDnsAccepts(builder, hasV4, hasV6, match);
        builder.Append($"    {match}tcp dport 53 reject with tcp reset\n");
        builder.Append($"    {match}udp dport 53 drop\n");
    }

    private static void AppendDnsAccepts(StringBuilder builder, bool hasV4, bool hasV6, string match = "")
    {
        if (hasV4)
            builder.Append($"    {match}meta l4proto {{ tcp, udp }} th dport 53 ip daddr @dns_v4 accept\n");
        if (hasV6)
            builder.Append($"    {match}meta l4proto {{ tcp, udp }} th dport 53 ip6 daddr @dns_v6 accept\n");
    }

    private static void AppendBlockRules(StringBuilder builder)
    {
        builder.Append("    meta l4proto tcp reject with tcp reset\n");
        builder.Append("    drop\n");
    }

    private static void AppendPassRules(StringBuilder builder, bool hasV4, bool hasV6)
    {
        if (hasV4)
            builder.Append("    ip daddr @pass_v4 accept\n");
        if (hasV6)
            builder.Append("    ip6 daddr @pass_v6 accept\n");
    }

    // What comes back to a device behind this one, whose address, a public IPv6 one or a LAN's where the LAN is not
    // split, is in no range the split names, from where the block let it go: the split's ranges and an out-of-tunnel
    // plan's resolvers, with those flows' ICMP errors. By the connection's original destination, never the reply's
    // source: a LAN's address is a local network's, which the split passes, so by source every device went out around
    // the block. Never a port forward's (dnat): its original destination is the router's own address, a private one
    // behind a modem, which the split passes too. A resolver's answer by the resolver that gives it, where the block
    // let the lookup go, which the VPN adapter's redirect of a container's lookup puts in place of the address asked.
    private static void AppendReplyRules(StringBuilder builder, bool hasPassV4, bool hasPassV6, bool hasDnsV4,
        bool hasDnsV6)
    {
        if (hasPassV4)
            builder.Append("    ct direction reply ct status ! dnat ct original ip daddr @pass_v4 accept\n");
        if (hasPassV6)
            builder.Append("    ct direction reply ct status ! dnat ct original ip6 daddr @pass_v6 accept\n");
        if (hasDnsV4)
            builder.Append("    ct direction reply ct reply ip saddr @dns_v4 ct reply proto-src 53 accept\n");
        if (hasDnsV6)
            builder.Append("    ct direction reply ct reply ip6 saddr @dns_v6 ct reply proto-src 53 accept\n");
    }

    private static string FormatRange(IpRange ipRange)
    {
        return ipRange.FirstIpAddress.Equals(ipRange.LastIpAddress)
            ? ipRange.FirstIpAddress.ToString()
            : $"{ipRange.FirstIpAddress}-{ipRange.LastIpAddress}";
    }

    // What loads the boot copy before the network comes up: systemd's unit, or OpenWrt's boot script.
    private Task EnsureBootLoad(string nftPath, CancellationToken cancellationToken)
    {
        if (IsSystemd)
            return EnsureBootUnit(nftPath, cancellationToken);

        if (IsProcd)
            return EnsureBootScript(nftPath, cancellationToken);

        VhLogger.Instance.LogWarning("Neither systemd nor procd here, so the kill switch's block does not outlast a reboot.");
        return Task.CompletedTask;
    }

    // The boot unit that loads the boot copy before the network comes up; written and enabled once, as its
    // content changes only with nft's path.
    private async Task EnsureBootUnit(string nftPath, CancellationToken cancellationToken)
    {
        var unit =
            "[Unit]\n" +
            "Description=VpnHood kill switch: its block, kept through a reboot\n" +
            "DefaultDependencies=no\n" +
            "After=local-fs.target\n" +
            "Before=network-pre.target\n" +
            "Wants=network-pre.target\n" +
            $"ConditionPathExists={BootFilePath}\n" +
            "\n" +
            "[Service]\n" +
            "Type=oneshot\n" +
            "RemainAfterExit=yes\n" +
            $"ExecStart={nftPath} -f {BootFilePath}\n" +
            "\n" +
            "[Install]\n" +
            "WantedBy=sysinit.target\n";

        if (File.Exists(BootUnitPath) && await File.ReadAllTextAsync(BootUnitPath, cancellationToken).Vhc() == unit)
            return;

        await FileUtils.WriteAllTextAtomicAsync(BootUnitPath, unit, cancellationToken).Vhc();
        await OsUtils.ExecuteCommandAsync("systemctl", "daemon-reload", cancellationToken).Vhc();
        await OsUtils.ExecuteCommandAsync("systemctl", $"enable {BootUnitName}", cancellationToken).Vhc();
    }

    // OpenWrt's boot script, which loads the boot copy after the firewall and before the network: at 19, as the firewall,
    // whose name sorts first, and whose reloads keep the tables of others; before 20, the network's. Written and enabled
    // once, as its content changes only with nft's path.
    private async Task EnsureBootScript(string nftPath, CancellationToken cancellationToken)
    {
        var script =
            "#!/bin/sh /etc/rc.common\n" +
            "# VpnHood kill switch: its block, kept through a reboot\n" +
            "START=19\n" +
            "\n" +
            "start() {\n" +
            $"\t[ -f {BootFilePath} ] || return 0\n" +
            $"\t{nftPath} -f {BootFilePath}\n" +
            "}\n";

        // one whose write was cut short, left not runnable or not enabled, is written and enabled again
        if (File.Exists(BootScriptPath) && File.Exists(BootScriptLinkPath) &&
            File.GetUnixFileMode(BootScriptPath).HasFlag(UnixFileMode.UserExecute) &&
            await File.ReadAllTextAsync(BootScriptPath, cancellationToken).Vhc() == script)
            return;

        await FileUtils.WriteAllTextAtomicAsync(BootScriptPath, script, cancellationToken).Vhc();
        File.SetUnixFileMode(BootScriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                             UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                             UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        await OsUtils.ExecuteCommandAsync(BootScriptPath, "enable", cancellationToken).Vhc();
    }

    // The named user, where the machine has one: its name, as nft resolves it when it loads a rule.
    private static string? FindUser(string userName)
    {
        const string passwdPath = "/etc/passwd";
        return File.Exists(passwdPath) &&
               File.ReadLines(passwdPath).Any(x => x.StartsWith(userName + ":", StringComparison.Ordinal))
            ? userName
            : null;
    }

    // nft's path, or null where nftables is not installed; a test runs the one the switch would
    internal static string? FindNft()
    {
        return NftPaths.FirstOrDefault(File.Exists);
    }

    // This process's cgroup, by which the block lets the service out: cgroup v2's own line, "0::<path>".
    private static async Task<string> GetCgroupPath(CancellationToken cancellationToken)
    {
        var lines = await File.ReadAllLinesAsync("/proc/self/cgroup", cancellationToken).Vhc();
        var path = lines
            .Where(x => x.StartsWith("0::", StringComparison.Ordinal))
            .Select(x => x[3..].Trim('/'))
            .FirstOrDefault();
        if (string.IsNullOrEmpty(path))
            throw new NotSupportedException("The kill switch needs the service in a cgroup v2 group of its own.");

        return path;
    }
}
