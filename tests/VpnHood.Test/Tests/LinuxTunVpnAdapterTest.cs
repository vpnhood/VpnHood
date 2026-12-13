using System.Net;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Net.VpnAdapters.LinuxTun;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

// What of the Linux adapter runs on any system: its checks and the commands it makes. What needs a TUN device, root
// and nft runs on Linux alone, in a container of its own, and is inconclusive elsewhere.
[TestClass]
public class LinuxTunVpnAdapterTest
{
    private const string RealNftPath = "/usr/sbin/nft";
    private static readonly IPAddress TestDnsServer = IPAddress.Parse("10.251.0.53");

    [TestMethod]
    public void An_adapter_says_it_can_protect_a_socket_before_its_first_start()
    {
        // the client asks once, when it is made, before any start: told no, it never bound a socket out of the tunnel
        using var adapter = new LinuxTunVpnAdapter(new LinuxVpnAdapterSettings {
            AdapterName = "vh-test",
            Blocking = false
        });
        Assert.IsTrue(adapter.CanProtectSocket);
    }

    [TestMethod]
    [DataRow("nameserver 2001:db8:0:0:0:0:0:1\n", true)]
    [DataRow("nameserver 2001:DB8::1\n", true)]
    [DataRow("nameserver 2001:db8::1\nnameserver 127.0.0.53\n", true)]
    [DataRow("nameserver 2001:db8::2\n", false)]
    [DataRow("nameserver not-an-address\n", false)]
    public void A_server_in_resolv_conf_is_known_by_its_address_not_by_its_text(string resolvConf, bool expected)
    {
        Assert.AreEqual(expected,
            LinuxTunVpnAdapter.IsResolvConfOnVpnDns(resolvConf, [IPAddress.Parse("2001:db8::1")]));
    }

    [TestMethod]
    public void An_untagged_tun_that_is_down_is_not_taken_for_the_apps_own()
    {
        var untagged = new LinuxTunInfo("vh-test", "", IsHeld: false, IsDown: false);

        // up, and no process holds it: one a version before tags left
        Assert.IsTrue(LinuxTunVpnAdapter.IsOwnLeftover(untagged, "vh-test", "com.example.app"));

        // down: whether a process holds it is not known, and with no tag nothing says it is this app's
        Assert.IsFalse(LinuxTunVpnAdapter.IsOwnLeftover(untagged with { IsDown = true }, "vh-test", "com.example.app"));
    }

    [TestMethod]
    public void NAT_leaves_by_the_interface_of_a_default_route()
    {
        Assert.AreEqual("eth0", LinuxTunVpnAdapter.ParseDefaultRouteInterface(
            "default via 192.168.1.1 dev eth0 proto dhcp src 192.168.1.20 metric 100 \n"));
        Assert.AreEqual("ens3", LinuxTunVpnAdapter.ParseDefaultRouteInterface(
            "default via fe80::1 dev ens3 proto ra metric 100 expires 1795sec pref medium\n"));
        Assert.AreEqual("ppp0", LinuxTunVpnAdapter.ParseDefaultRouteInterface("default dev ppp0 scope link \n"));

        // no route of the IP version, as IPv4's on a host with IPv6 alone
        Assert.ThrowsExactly<InvalidOperationException>(() => LinuxTunVpnAdapter.ParseDefaultRouteInterface(""));

        // a multipath route, which the rules' one interface cannot cover
        Assert.ThrowsExactly<InvalidOperationException>(() => LinuxTunVpnAdapter.ParseDefaultRouteInterface(
            "default proto ra metric 1024 pref medium\\\tnexthop via fe80::1 dev eth0 weight 1 " +
            "\\\tnexthop via fe80::2 dev eth1 weight 1 \n"));

        // a name that no command of root's may carry
        Assert.ThrowsExactly<InvalidOperationException>(() => LinuxTunVpnAdapter.ParseDefaultRouteInterface(
            "default via 10.0.0.1 dev eth0;reboot proto static\n"));
    }

    [TestMethod]
    public void The_links_DNS_domains_are_read_as_resolvectl_lists_them()
    {
        // as systemd 259 prints them: a search domain as it is, a routing domain with ~, a character of a label
        // that is no letter as a backslash and three digits, and a link with none ending at its colon
        const string list =
            "Global:\n" +
            "Link 2 (eth0): lan ~corp.example\n" +
            "Link 3 (vh-test): ~.\n" +
            "Link 4 (docker0):\n" +
            "Link 12 (wl(an)0): a\\032b.example\n" +
            "Link 1000000000 (veth9): corp.example\n";

        var links = LinuxLinkDomains.ParseAll(list);
        Assert.HasCount(5, links);
        Assert.AreEqual(2, links[0].Index);
        Assert.AreEqual("eth0", links[0].Name);
        CollectionAssert.AreEqual(new[] { "lan", "~corp.example" }, links[0].Domains.ToArray());
        CollectionAssert.AreEqual(new[] { "~." }, links[1].Domains.ToArray());
        Assert.IsEmpty(links[2].Domains);
        Assert.AreEqual(12, links[3].Index);
        Assert.AreEqual("wl(an)0", links[3].Name);
        Assert.AreEqual(1000000000, links[4].Index);
        Assert.IsFalse(links.Any(x => x.IsManagedByNetworkd));

        // the adapter's record is the same lines, so what it took off a link is read back as it was
        var record = string.Join('\n', links.Select(x => x.ToLine())) + "\n";
        Assert.AreEqual(list["Global:\n".Length..], record);

        // the record alone marks a link that systemd-networkd managed
        var managed = LinuxLinkDomains.ParseAll("ManagedLink 2 (eth0): lan\n").Single();
        Assert.IsTrue(managed.IsManagedByNetworkd);
        Assert.AreEqual("ManagedLink 2 (eth0): lan", managed.ToLine());
    }

    [TestMethod]
    [DataRow("Link 2 (eth0): lan'; reboot; '\n")]
    [DataRow("Link 2 (eth0): $(reboot).example\n")]
    [DataRow("Link 2 (eth0): lan `reboot`\n")]
    [DataRow("Link two (eth0): lan\n")]
    [DataRow("Link 0 (eth0): lan\n")]
    [DataRow("Link 99999999999 (eth0): lan\n")]
    [DataRow("Link 2 eth0: lan\n")]
    public void A_links_line_that_resolvectl_would_not_write_is_refused(string list)
    {
        // A domain goes onto root's command line when it is given back, between single quotes. And a link's line
        // that is passed over is a link whose domains stay, unseen
        Assert.ThrowsExactly<FormatException>(() => LinuxLinkDomains.ParseAll(list));
    }

    [TestMethod]
    [DataRow("nameserver 127.0.0.53\noptions edns0 trust-ad\n", true)]
    [DataRow("nameserver 127.0.0.54\n", true)]
    [DataRow("nameserver 10.255.0.1\n", false)]
    [DataRow("", false)]
    public void Systemd_resolved_answers_where_resolv_conf_names_its_stub(string resolvConf, bool expected)
    {
        // The other links' domains are taken off where systemd-resolved answers the host's lookups, whichever
        // command took the VPN's servers: a resolvconf may be systemd-resolved's own
        Assert.AreEqual(expected, LinuxTunVpnAdapter.IsResolvConfOnResolved(resolvConf));
    }

    [TestMethod]
    [DataRow("ADMIN_STATE=configured\nOPER_STATE=routable\n", true)]
    [DataRow("ADMIN_STATE=configuring\n", true)]
    [DataRow("ADMIN_STATE=failed\n", true)]
    [DataRow("ADMIN_STATE=unmanaged\nOPER_STATE=routable\n", false)]
    [DataRow("ADMIN_STATE=pending\n", false)]
    [DataRow("ADMIN_STATE=initialized\n", false)]
    [DataRow("OPER_STATE=routable\n", false)]
    public void A_link_is_systemd_networkds_by_its_setup_state(string linkState, bool expected)
    {
        // such a link gets its DNS domains back by a revert, any other by the domains themselves: the states are
        // the ones systemd-resolved goes by, and networkd writes the file for a link it leaves alone too
        Assert.AreEqual(expected, LinuxTunVpnAdapter.IsManagedByNetworkd(linkState));
    }

    [TestMethod]
    public void NAT_is_made_in_chains_of_the_adapters_own()
    {
        // each chain is filled before the jump that leads to it; no rule goes among the other tools' rules
        var commands = LinuxTunVpnAdapter.CreateNatCommands("vh-test", IpNetwork.Parse("10.255.0.0/16"), "eth0");
        CollectionAssert.AreEqual(new[] {
            "iptables -w 5 -t nat -N vpnhood_nat_vh-test",
            "iptables -w 5 -t nat -A vpnhood_nat_vh-test -s 10.255.0.0/16 -o eth0 -j MASQUERADE",
            "iptables -w 5 -t nat -A POSTROUTING -j vpnhood_nat_vh-test",
            "iptables -w 5 -N vpnhood_nat_vh-test",
            "iptables -w 5 -A vpnhood_nat_vh-test -i vh-test -o eth0 -j ACCEPT",
            "iptables -w 5 -A vpnhood_nat_vh-test -i eth0 -o vh-test -m state --state RELATED,ESTABLISHED -j ACCEPT",
            "iptables -w 5 -A FORWARD -j vpnhood_nat_vh-test"
        }, commands.ToArray());

        // an IPv6 network's are ip6tables'; the longest adapter name still makes a chain name iptables takes
        var longName = new string('a', 15);
        var commandsV6 = LinuxTunVpnAdapter.CreateNatCommands(longName, IpNetwork.Parse("fd00::/64"), "eth0");
        Assert.IsTrue(commandsV6.All(x => x.StartsWith("ip6tables -w 5 ", StringComparison.Ordinal)));
        Assert.IsTrue(commandsV6[0].EndsWith($" -N vpnhood_nat_{longName}", StringComparison.Ordinal));
        Assert.IsTrue($"vpnhood_nat_{longName}".Length <= 28);
    }

    [TestMethod]
    public void NAT_without_iptables_is_a_table_of_the_adapters_own()
    {
        // the old table goes in the same load, made first, as deleting one that is not there fails the load; the
        // masquerade alone, as an accept in this table could not pass what another table drops
        var ruleset = LinuxTunVpnAdapter.CreateNatRuleset("vh-test", IpNetwork.Parse("10.255.0.0/16"), "eth0");
        Assert.AreEqual(
            "table ip vpnhood_nat_vh-test\n" +
            "delete table ip vpnhood_nat_vh-test\n" +
            "table ip vpnhood_nat_vh-test {\n" +
            "  chain postrouting {\n" +
            "    type nat hook postrouting priority 100; policy accept;\n" +
            "    ip saddr 10.255.0.0/16 oifname \"eth0\" masquerade\n" +
            "  }\n" +
            "}\n", ruleset);

        // an IPv6 network's is an ip6 table, with no single quote, which would end the shell's quoting of the load
        var rulesetV6 = LinuxTunVpnAdapter.CreateNatRuleset("vh-test", IpNetwork.Parse("fd00::/64"), "pppoe-wan");
        StringAssert.StartsWith(rulesetV6, "table ip6 vpnhood_nat_vh-test\n", StringComparison.Ordinal);
        StringAssert.Contains(rulesetV6, "    ip6 saddr fd00::/64 oifname \"pppoe-wan\" masquerade\n",
            StringComparison.Ordinal);
        Assert.IsFalse(rulesetV6.Contains('\''));
    }

    [TestMethod]
    public void NAT_gives_the_network_its_own_IPv6_route_where_the_hosts_serves_its_own_addresses_alone()
    {
        var network = IpNetwork.Parse("fd12:2020::/48");

        // OpenWrt's, by its WAN's gateway and interface
        Assert.AreEqual("ip -6 route replace default from fd12:2020::/48 via fe80::1 dev eth1 metric 4243",
            LinuxTunVpnAdapter.CreateNatDefaultRouteCommand(
                "default from 2001:db8:1:2::/64 via fe80::1 dev eth1 proto static metric 512 pref medium\n" +
                "default from 2001:db8:5::/56 via fe80::1 dev eth1 proto static metric 512 pref medium\n", network));

        // one with no gateway, as PPPoE's
        Assert.AreEqual("ip -6 route replace default from fd12:2020::/48 dev pppoe-wan metric 4243",
            LinuxTunVpnAdapter.CreateNatDefaultRouteCommand(
                "default from 2001:db8:1:2::/64 dev pppoe-wan proto static metric 512 pref medium\n", network));

        // a route that serves every source needs none
        Assert.IsNull(LinuxTunVpnAdapter.CreateNatDefaultRouteCommand(
            "default via fe80::1 dev ens3 proto ra metric 100 expires 1795sec pref medium\n", network));

        // a gateway that no command of root's may carry
        Assert.ThrowsExactly<InvalidOperationException>(() => LinuxTunVpnAdapter.CreateNatDefaultRouteCommand(
            "default from 2001:db8:1:2::/64 via fe80::1;reboot dev eth1 proto static\n", network));
    }

    [TestMethod]
    public void NAT_removes_only_an_IPv6_default_route_of_the_networks_own()
    {
        var network = IpNetwork.Parse("fd12:2020::/48");

        // a Linux server's, whose "default from" the kernel would take for its own: nothing to remove
        Assert.IsFalse(LinuxTunVpnAdapter.HasNatDefaultRoute(
            "default via 2604:2dc0:202:300::1 dev ens3 proto static metric 1024 pref medium\n", network));
        Assert.IsFalse(LinuxTunVpnAdapter.HasNatDefaultRoute("", network));

        // OpenWrt's, before a start gave the network a route of its own and after
        const string openWrtRoute = "default from 2001:db8:1:2::/64 via fe80::1 dev eth1 proto static metric 512 pref medium\n";
        Assert.IsFalse(LinuxTunVpnAdapter.HasNatDefaultRoute(openWrtRoute, network));
        Assert.IsTrue(LinuxTunVpnAdapter.HasNatDefaultRoute(
            openWrtRoute + "default from fd12:2020::/48 via fe80::1 dev eth1 metric 1024 pref medium\n", network));

        // a source ip prints as an address alone, a /128, and one that reads as no network
        Assert.IsFalse(LinuxTunVpnAdapter.HasNatDefaultRoute("default from fd12:2020:: dev eth1\n", network));
        Assert.IsTrue(LinuxTunVpnAdapter.HasNatDefaultRoute("default from fd12:2020::1 dev eth1 metric 4243\n",
            IpNetwork.Parse("fd12:2020::1/128")));
        Assert.IsFalse(LinuxTunVpnAdapter.HasNatDefaultRoute("default from fd12:2020::zz dev eth1\n", network));
    }

    // The removal of the redirect an adapter loaded was asked only where nft was there, so a missing nft passed for
    // a removal done; a leftover's cleanup at the app's start still asks only where it is there
    [TestMethod]
    public void The_redirect_an_adapter_loaded_is_removed_by_nft_itself()
    {
        var loaded = LinuxTunVpnAdapter.CreateDnsRedirectRemovalCommand("vh-test", hasIpV6: true, isLoaded: true);
        Assert.AreEqual(
            "printf '%s' 'table ip vpnhood_dns_vh-test\ndelete table ip vpnhood_dns_vh-test\n" +
            "table ip6 vpnhood_dns_vh-test\ndelete table ip6 vpnhood_dns_vh-test\n' | nft -f -", loaded);

        Assert.AreEqual($"if command -v nft >/dev/null; then {loaded}; fi",
            LinuxTunVpnAdapter.CreateDnsRedirectRemovalCommand("vh-test", hasIpV6: true, isLoaded: false));
    }

    // The DNS redirect's servers were forgotten before its removal, whose failure was lost: the table stayed until the
    // next start replaced it. A failed removal is tried once more while the tun holds the name; one that fails for good
    // ends the stop all the same; an adapter that has let the name go never removes its successor's table; and a
    // removal with no nft to run fails, where it passed for done.
    // It runs as root on Linux with nft, in a privileged container with no network (docker run --privileged --network
    // none) that has a dummy interface with the default route, a resolv.conf naming TestDnsServer, which the adapter's
    // start checks it uses, and VH_ISOLATED_LINUX_TEST=1, its explicit opt-in to the privileged commands. Its adapters'
    // names are the run's own, so it removes only what the run made
    [TestMethod]
    [DoNotParallelize] // the test's nft, resolvectl and resolvconf go first on the process's PATH
    public async Task Failed_DNS_removal_finishes_before_the_TUN_name_is_released()
    {
        if (!OperatingSystem.IsLinux() || !Environment.IsPrivilegedProcess || !File.Exists(RealNftPath) ||
            Environment.GetEnvironmentVariable("VH_ISOLATED_LINUX_TEST") != "1" ||
            !(await File.ReadAllTextAsync("/etc/resolv.conf")).Contains($"nameserver {TestDnsServer}"))
            Assert.Inconclusive(
                $"It needs Linux, root, nft, VH_ISOLATED_LINUX_TEST=1 and a container whose resolv.conf names " +
                $"{TestDnsServer}.");

        var adapterName = $"vhdns{Random.Shared.Next(0x100000):x5}";
        var noNftAdapterName = adapterName + "n";
        var toolFolder = Directory.CreateTempSubdirectory("vh-dns-redirect-").FullName;
        var path = Environment.GetEnvironmentVariable("PATH");
        try {
            // the redirect is real, the host's DNS settings are not touched: resolvectl and resolvconf take everything
            await WriteTool(toolFolder, "nft", CreateNftWrapper(adapterName));
            await WriteTool(toolFolder, "resolvectl", "#!/bin/bash\nexit 0\n");
            await WriteTool(toolFolder, "resolvconf",
                "#!/bin/bash\nif [[ \" $* \" == *\" -a \"* ]]; then cat >/dev/null; fi\nexit 0\n");

            Environment.SetEnvironmentVariable("PATH", $"{toolFolder}:{path}");

            await Test_DnsRedirectRemovedOnSecondTry(adapterName, toolFolder);
            await Test_DnsRedirectLeftByStaleAdapter(adapterName, toolFolder);
            await Test_DnsRedirectRemovalWithoutNft(noNftAdapterName, toolFolder);
        }
        finally {
            Environment.SetEnvironmentVariable("PATH", path);
            foreach (var name in new[] { adapterName, noNftAdapterName })
                await OsUtils.ExecuteShellCommandAsync(
                    $"{RealNftPath} delete table ip vpnhood_dns_{name} 2>/dev/null; " +
                    $"{RealNftPath} delete table ip6 vpnhood_dns_{name} 2>/dev/null; " +
                    $"ip link delete {name} 2>/dev/null; " +
                    $"rm -f /run/udev/rules.d/90-{name}.rules; true", CancellationToken.None);

            Directory.Delete(toolFolder, recursive: true);
        }
    }

    // The test's nft: a removal of the redirect's table, a load with no chain, notes whether the adapter's interface
    // was still there, then fails while fail-removal is beside it, and only once where fail-once is too. Everything
    // else goes to the real nft
    private static string CreateNftWrapper(string adapterName)
    {
        return "#!/bin/bash\n" +
               "folder=${0%/*}\n" +
               "if [[ \"$*\" == \"-f -\" ]]; then\n" +
               "  input=$(cat)\n" +
               "  if [[ \"$input\" == *\"delete table\"* && \"$input\" != *chain* ]]; then\n" +
               $"    if [[ -e /sys/class/net/{adapterName} ]]; then echo up; else echo gone; fi >> $folder/removals\n" +
               "    if [[ -e $folder/fail-removal ]]; then\n" +
               "      [[ -e $folder/fail-once ]] && rm -f $folder/fail-removal $folder/fail-once\n" +
               "      echo 'The test refuses this removal.' >&2\n" +
               "      exit 1\n" +
               "    fi\n" +
               "  fi\n" +
               "  printf '%s' \"$input\" | " + RealNftPath + " -f -\n" +
               "  exit $?\n" +
               "fi\n" +
               "exec " + RealNftPath + " \"$@\"\n";
    }

    private static async Task Test_DnsRedirectRemovedOnSecondTry(string adapterName, string toolFolder)
    {
        await using var adapter = await StartDnsAdapter(adapterName);
        Assert.IsTrue(await IsDnsRedirectLoaded(adapterName));

        await File.WriteAllTextAsync(Path.Combine(toolFolder, "fail-removal"), "");
        await File.WriteAllTextAsync(Path.Combine(toolFolder, "fail-once"), "");
        await adapter.Stop();

        Assert.IsFalse(await IsDnsRedirectLoaded(adapterName), "The failed removal left the redirect.");
        Assert.IsFalse(LinuxTunInfo.InterfaceExists(adapterName));
        CollectionAssert.AreEqual(new[] { "up", "up" }, await TakeRemovals(toolFolder),
            "The second removal came after the interface had gone.");
    }

    private static async Task Test_DnsRedirectLeftByStaleAdapter(string adapterName, string toolFolder)
    {
        // a removal that fails for good, both tries while the interface is there: the stop ends, and the name is free
        await using var staleAdapter = await StartDnsAdapter(adapterName);
        await File.WriteAllTextAsync(Path.Combine(toolFolder, "fail-removal"), "");
        await staleAdapter.Stop();
        Assert.IsFalse(LinuxTunInfo.InterfaceExists(adapterName));
        CollectionAssert.AreEqual(new[] { "up", "up" }, await TakeRemovals(toolFolder));
        File.Delete(Path.Combine(toolFolder, "fail-removal"));

        // the name's next adapter loads its own redirect, which the stale one's close leaves
        await using var successor = await StartDnsAdapter(adapterName);
        await staleAdapter.DisposeAsync();
        Assert.IsTrue(await IsDnsRedirectLoaded(adapterName), "The stale adapter removed its successor's redirect.");
        Assert.IsEmpty(await TakeRemovals(toolFolder));
    }

    // nft gone by the stop, as an uninstall would take it: both tries fail, the second says so, and the redirect stays,
    // nothing having removed it. PATH keeps the folders with ip and bash, and the test's resolvectl and resolvconf,
    // but none with nft. An adapter of its own, as the warning it waits for is new: an earlier row's names another
    private static async Task Test_DnsRedirectRemovalWithoutNft(string adapterName, string toolFolder)
    {
        var logCapture = TestLogCapture.Instance; // in the log before the stop
        var warning = $"Could not remove the DNS redirect of {adapterName}.";
        await using var adapter = await StartDnsAdapter(adapterName);
        Assert.IsTrue(await IsDnsRedirectLoaded(adapterName));
        var path = Environment.GetEnvironmentVariable("PATH");
        var noNftFolder = Directory.CreateDirectory(Path.Combine(toolFolder, "no-nft")).FullName;
        File.Copy(Path.Combine(toolFolder, "resolvectl"), Path.Combine(noNftFolder, "resolvectl"));
        File.Copy(Path.Combine(toolFolder, "resolvconf"), Path.Combine(noNftFolder, "resolvconf"));
        Environment.SetEnvironmentVariable("PATH", $"{noNftFolder}:/usr/bin:/bin");
        var warningCount = logCapture.GetWarnings().Count(x => x == warning);
        try {
            Assert.AreEqual("absent present", (await OsUtils.ExecuteShellCommandAsync(
                "echo $(command -v nft >/dev/null && echo present || echo absent) " +
                "$(command -v ip >/dev/null && echo present || echo absent)", CancellationToken.None)).Trim(),
                "nft is still found, or ip is not.");

            await adapter.Stop();
        }
        finally {
            Environment.SetEnvironmentVariable("PATH", path);
        }

        Assert.IsFalse(LinuxTunInfo.InterfaceExists(adapterName));
        Assert.IsGreaterThan(warningCount, logCapture.GetWarnings().Count(x => x == warning),
            "The removal with no nft passed for done.");

        Assert.IsTrue(await IsDnsRedirectLoaded(adapterName), "A removal with no nft removed the redirect.");
    }

    // the removals the test's nft has noted since the last take
    private static async Task<string[]> TakeRemovals(string toolFolder)
    {
        var file = Path.Combine(toolFolder, "removals");
        if (!File.Exists(file))
            return [];

        var removals = await File.ReadAllLinesAsync(file);
        File.Delete(file);
        return removals;
    }

    private static async Task<LinuxTunVpnAdapter> StartDnsAdapter(string adapterName)
    {
        var adapter = new LinuxTunVpnAdapter(new LinuxVpnAdapterSettings {
            AdapterName = adapterName,
            Blocking = false
        });

        await adapter.Start(new VpnAdapterOptions {
            SessionName = "VhDnsTest",
            VirtualIpNetworkV4 = IpNetwork.Parse("10.251.0.0/24"),
            DnsServers = [TestDnsServer]
        }, CancellationToken.None);

        return adapter;
    }

    private static async Task<bool> IsDnsRedirectLoaded(string adapterName)
    {
        var output = await OsUtils.ExecuteShellCommandAsync(
            $"{RealNftPath} list table ip vpnhood_dns_{adapterName} >/dev/null 2>&1 && echo yes || echo no",
            CancellationToken.None);

        return output.Trim() == "yes";
    }

    private static async Task WriteTool(string folder, string name, string script)
    {
        var path = Path.Combine(folder, name);
        await File.WriteAllTextAsync(path, script);
        await OsUtils.ExecuteShellCommandAsync($"chmod +x {path}", CancellationToken.None);
    }
}
