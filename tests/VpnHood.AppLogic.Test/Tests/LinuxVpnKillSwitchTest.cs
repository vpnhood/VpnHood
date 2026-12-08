using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using VpnHood.Core.Client.Devices.Linux;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.AppLogic.Test.Tests;

// no test base: its helper starts a test web server with a Windows-only socket call, which Linux refuses
[TestClass]
public class LinuxVpnKillSwitchTest
{
    public required TestContext TestContext { get; set; }

    // A router's block holds its network, not itself: the device's blocked the router's own traffic, which cut its LAN's
    // DHCP, its DNS answers and its pages, and its clock. Nor what the LAN sends the router: a router its LAN cannot
    // reach while the block holds it, to turn the switch off, is reset to its factory settings. The network resolver's
    // lookups stay held, which it makes for the devices behind it; what it forwards is held as on a desktop.
    [TestMethod]
    public void A_gateway_holds_its_network_not_itself()
    {
        var rules = VpnKillSwitchRules.CreateBySettings("VpnHoodClient", IpNetwork.All.ToIpRanges(),
            splitLocalNetwork: true);
        var device = new LinuxVpnKillSwitch("linux-kill-switch-test") { LanResolverUser = "dnsmasq" };
        var gateway = new LinuxVpnKillSwitch("linux-kill-switch-test") { LanResolverUser = "dnsmasq", IsGateway = true };

        var deviceOutput = ReadChain(device.CreateRuleset(rules, "vhtun", "system.slice/vh.service"), "output");
        var gatewayRuleset = gateway.CreateRuleset(rules, "vhtun", cgroupPath: null);
        var gatewayOutput = ReadChain(gatewayRuleset, "output");
        var gatewayForward = ReadChain(gatewayRuleset, "forward");

        // no chain on what comes in: an input or prerouting one would hold the LAN's way to the router's pages, SSH,
        // DHCP and DNS
        var hooks = Regex.Matches(gatewayRuleset, @"\bhook (\w+)").Select(x => x.Groups[1].Value).ToArray();
        CollectionAssert.AreEqual(new[] { "output", "forward" }, hooks, "The block holds what the router takes in.");

        // the device's own block ends in a drop, which a gateway's must not have: of its own traffic, only the
        // resolver's lookups are held, never its answers to the LAN
        Assert.AreEqual("drop", deviceOutput[^1]);
        Assert.AreEqual("type filter hook output priority filter; policy accept;", gatewayOutput[0]);
        CollectionAssert.AreEqual(Array.Empty<string>(), gatewayOutput.Skip(1)
                .Where(x => !x.EndsWith(" accept", StringComparison.Ordinal) &&
                            !(x.StartsWith("meta skuid \"dnsmasq\" ", StringComparison.Ordinal) &&
                              x.Contains(" dport 53 ", StringComparison.Ordinal)))
                .ToArray(),
            "The gateway holds more of its own traffic than its resolver's lookups.");
        CollectionAssert.Contains(gatewayOutput, "meta skuid \"dnsmasq\" udp dport 53 drop");
        CollectionAssert.Contains(gatewayOutput, "meta skuid \"dnsmasq\" tcp dport 53 reject with tcp reset");
        Assert.AreEqual("oifname \"vhtun\" accept", gatewayOutput[1], "The tunnel was not let out first.");

        // what it forwards, its network's traffic, is held as a desktop's forward chain holds it; what comes back
        // from the split's ranges goes, though the LAN's own address is in none of them
        Assert.AreEqual("drop", gatewayForward[^1]);
        CollectionAssert.Contains(gatewayForward, "udp dport 53 drop");
        CollectionAssert.Contains(gatewayForward, "ct direction reply ct status ! dnat ct original ip daddr @pass_v4 accept",
            "A reply from the split's ranges was held, or a port forward's went.");
        Assert.IsFalse(gatewayForward.Any(x => x.Contains("saddr", StringComparison.Ordinal)),
            "A device behind the gateway went out by its own local address, or a port forward's answer did.");
    }

    // DNS that NAT sent elsewhere, as the VPN adapter's redirect of a rootless container's lookup to the VPN's server,
    // still names its first route's interface in the output hook: the output chain's DNS block dropped the redirect's
    // lookups, and its tunnel rule let out DNS that NAT moved off the tunnel. It is judged where it leaves instead, by
    // the port it was sent to and by the one NAT gave it, as a NAT between port 53 and another leaves it DNS.
    [TestMethod]
    public void DNS_that_NAT_sent_elsewhere_goes_by_the_tunnel_alone()
    {
        var rules = VpnKillSwitchRules.CreateBySettings("VpnHoodClient", IpNetwork.All.ToIpRanges(),
            splitLocalNetwork: true);

        var ruleset = new LinuxVpnKillSwitch("linux-kill-switch-test") { LanResolverUser = "dnsmasq" }
            .CreateRuleset(rules, "vhtun", "system.slice/vh.service");

        var output = ReadChain(ruleset, "output");
        foreach (var port in new[] { "ct original proto-dst 53", "ct reply proto-src 53" }) {
            var natDns = Array.IndexOf(output,
                $"meta l4proto {{ tcp, udp }} ct direction original ct status dnat {port} accept");

            Assert.IsGreaterThanOrEqualTo(0, natDns, $"The output chain held DNS that NAT sent elsewhere ({port}).");
            Assert.IsLessThan(Array.IndexOf(output, "udp dport 53 drop"), natDns,
                "The output chain's DNS block came first.");
        }

        CollectionAssert.AreEqual(new[] {
            "type filter hook postrouting priority filter; policy accept;",
            "oifname \"vhtun\" accept",
            "oifname \"lo\" accept",
            "meta l4proto { tcp, udp } ct direction original ct status dnat ct original proto-dst 53 drop",
            "meta l4proto { tcp, udp } ct direction original ct status dnat ct reply proto-src 53 drop"
        }, ReadChain(ruleset, "postrouting"), "DNS that NAT sent elsewhere left by another interface.");
    }

    // An out-of-tunnel plan's resolvers, on Allow Bypass VPN where a split or the server leaves them out, are where
    // the VPN adapter's redirect sends a container's lookup: the forward chain lets it out to them, and so must the
    // postrouting chain
    [TestMethod]
    public void DNS_that_NAT_sent_to_an_out_of_tunnel_plans_resolver_leaves()
    {
        var bySettings = VpnKillSwitchRules.CreateBySettings("VpnHoodClient", IpNetwork.All.ToIpRanges(),
            splitLocalNetwork: true);

        var rules = new VpnKillSwitchRules {
            AdapterName = "VpnHoodClient",
            PassIpRanges = bySettings.PassIpRanges,
            DnsServers = [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888")]
        };

        var ruleset = new LinuxVpnKillSwitch("linux-kill-switch-test") { LanResolverUser = "dnsmasq" }
            .CreateRuleset(rules, "vhtun", "system.slice/vh.service");

        CollectionAssert.AreEqual(new[] {
            "type filter hook postrouting priority filter; policy accept;",
            "oifname \"vhtun\" accept",
            "oifname \"lo\" accept",
            "meta l4proto { tcp, udp } th dport 53 ip daddr @dns_v4 accept",
            "meta l4proto { tcp, udp } th dport 53 ip6 daddr @dns_v6 accept",
            "meta l4proto { tcp, udp } ct direction original ct status dnat ct original proto-dst 53 drop",
            "meta l4proto { tcp, udp } ct direction original ct status dnat ct reply proto-src 53 drop"
        }, ReadChain(ruleset, "postrouting"), "DNS that NAT sent to an out-of-tunnel plan's resolver was dropped.");
    }

    // A container's lookup that the VPN adapter's redirect sent to an out-of-tunnel plan's resolver is answered by that
    // resolver, not by the address it asked; where the split takes the container's own address into the tunnel, as
    // with no range passing at all, only the answer's own rule lets it back in
    [TestMethod]
    public void An_out_of_tunnel_plans_resolver_answers_a_device_the_split_takes_in()
    {
        var bySettings = VpnKillSwitchRules.CreateBySettings("VpnHoodClient", IpNetwork.All.ToIpRanges(),
            splitLocalNetwork: false);

        var rules = new VpnKillSwitchRules {
            AdapterName = "VpnHoodClient",
            PassIpRanges = bySettings.PassIpRanges,
            DnsServers = [IPAddress.Parse("192.168.1.5"), IPAddress.Parse("fd00::5")]
        };

        var forward = ReadChain(new LinuxVpnKillSwitch("linux-kill-switch-test")
            .CreateRuleset(rules, "vhtun", "system.slice/vh.service"), "forward");

        Assert.IsFalse(forward.Any(x => x.Contains("@pass_v", StringComparison.Ordinal)), "A range passed.");
        foreach (var answer in new[] {
                     "ct direction reply ct reply ip saddr @dns_v4 ct reply proto-src 53 accept",
                     "ct direction reply ct reply ip6 saddr @dns_v6 ct reply proto-src 53 accept"
                 }) {
            var index = Array.IndexOf(forward, answer);
            Assert.IsGreaterThanOrEqualTo(0, index, $"The resolver's answer was held ({answer}).");
            Assert.IsLessThan(Array.IndexOf(forward, "drop"), index, "The block came first.");
        }
    }

    // A chain's rules, each trimmed, its hook line first
    private static string[] ReadChain(string ruleset, string name)
    {
        var start = ruleset.IndexOf($"  chain {name} {{\n", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, start, $"The ruleset has no {name} chain.");
        var end = ruleset.IndexOf("  }\n", start, StringComparison.Ordinal);
        return ruleset[start..end].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Skip(1).ToArray();
    }

    // A block whose table the kernel no longer ran, as after a reboot before its boot unit loaded it, or with no
    // systemd to load it, read as up from its boot copy, though nothing filtered. Only the kernel's table says so now.
    // A table and folders of the test's own, which no block of the machine's shares; the same table in the kernel reads
    // as up first, so a switch that reads no table at all, as with no nft, does not pass
    [TestMethod]
    public async Task A_block_with_only_its_boot_copy_is_not_up()
    {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess)
            Assert.Inconclusive("Linux as root only: the block's table is the kernel's.");

        var nftPath = LinuxVpnKillSwitch.FindNft() ??
                      throw new AssertInconclusiveException("With nftables only: the block's table is the kernel's.");

        var folderPath = Path.Combine(Path.GetTempPath(), "vh-kill-switch-test-" + Guid.NewGuid().ToString("N"));
        var tableName = "vh_test_" + Guid.NewGuid().ToString("N")[..12];
        var killSwitch = new LinuxVpnKillSwitch("linux-kill-switch-test") {
            TableName = tableName,
            RunFolder = Path.Combine(folderPath, "run"),
            BootFolder = Path.Combine(folderPath, "boot")
        };

        // the table in the kernel, tagged as the switch tags it, with no chain: it filters nothing
        var ruleset = $"table inet {tableName} {{\n  comment \"{killSwitch.OwnerTag}\"\n}}\n";
        Directory.CreateDirectory(killSwitch.BootFolder);
        try {
            var rulesetPath = Path.Combine(folderPath, "table.nft");
            await File.WriteAllTextAsync(rulesetPath, ruleset, TestContext.CancellationToken);
            try {
                await RunNft(nftPath, ["-f", rulesetPath], TestContext.CancellationToken);
                Assert.IsTrue(await killSwitch.IsBlocking(TestContext.CancellationToken),
                    "The kernel's table read as none.");

                await RunNft(nftPath, ["delete", "table", "inet", tableName], TestContext.CancellationToken);

                // its boot copy alone
                await File.WriteAllTextAsync(Path.Combine(killSwitch.BootFolder, "block.nft"), ruleset,
                    TestContext.CancellationToken);

                Assert.IsFalse(await killSwitch.IsBlocking(TestContext.CancellationToken));
            }
            finally {
                // a time of its own, as the test's end may be what brought it here; gone already where the test ran, and
                // a table left behind fails the test
                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await RunNft(nftPath, ["delete", "table", "inet", tableName], cleanupCts.Token, throwOnError: false);
                var tables = await RunNft(nftPath, ["list", "tables"], cleanupCts.Token);
                if (tables.Contains($"inet {tableName}", StringComparison.Ordinal))
                    throw new InvalidOperationException($"The test's table {tableName} is left behind.");
            }
        }
        finally {
            Directory.Delete(folderPath, recursive: true);
        }
    }

    // nft with its arguments as given, a path with spaces too; one whose wait ends is killed and waited for, so none
    // outlives the test
    // nft's output
    private static async Task<string> RunNft(string nftPath, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken, bool throwOnError = true)
    {
        var startInfo = new ProcessStartInfo(nftPath) {
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("nft did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        try {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) {
            process.Kill();
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }

        if (throwOnError && process.ExitCode != 0)
            throw new InvalidOperationException(
                $"nft {string.Join(' ', arguments)} failed: {await process.StandardError.ReadToEndAsync(cancellationToken)}");

        return await output;
    }
}
