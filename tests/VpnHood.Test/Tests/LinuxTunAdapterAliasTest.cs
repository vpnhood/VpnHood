using System.Net;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.VpnAdapters.LinuxTun;

namespace VpnHood.Test.Tests;

[TestClass]
public class LinuxTunAdapterAliasTest
{
    [TestMethod]
    [DataRow("nameserver 127.0.0.53\noptions edns0 trust-ad\nsearch .\n", true)]
    [DataRow("# a comment\r\nnameserver 127.0.0.54\r\n", true)]
    [DataRow("nameserver 8.8.8.8\nnameserver 8.8.4.4\n", true)]
    [DataRow("nameserver 192.168.1.1\n", false)]
    [DataRow("nameserver 127.0.0.53\nnameserver 192.168.1.1\n", false)]
    [DataRow("nameserver 127.0.0.1\n", false)]
    [DataRow("# nameserver 127.0.0.53\n", false)]
    [DataRow("", false)]
    public void ResolvConfMustUseTheVpnDns(string resolvConf, bool expected)
    {
        var vpnDns = new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4") };
        Assert.AreEqual(expected, LinuxTunVpnAdapter.IsResolvConfOnVpnDns(resolvConf, vpnDns));
    }

    [TestMethod]
    public void DnsRedirectCoversTheLocalNetworkAndItsServers()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("VpnHoodClient", ["eth0"],
            [IpNetwork.Parse("192.168.1.20/24")],
            ["192.168.1.1", "10.0.0.2", "8.8.8.8", "127.0.0.53", "fe80::1%2", "not-an-address"],
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4")], useExclusiveDns: false, hasIpV6: true);

        // the way in from the local network and this machine's own address stay as they are
        StringAssert.Contains(ruleset, "iifname { \"eth0\" } return\n");
        StringAssert.Contains(ruleset, "ip daddr { 192.168.1.20 } return\n");

        // a server on the network is inside it, one off it is added, and the rest are not asked about
        StringAssert.Contains(ruleset, "ip daddr { 10.0.0.2/32, 192.168.1.0/24 } udp dport 53 dnat to 8.8.8.8\n");
        StringAssert.Contains(ruleset, "ip daddr { 10.0.0.2/32, 192.168.1.0/24 } tcp dport 53 dnat to 8.8.8.8\n");
    }

    [TestMethod]
    public void DnsRedirectRefusesAFamilyTheVpnDnsDoesNotHave()
    {
        var localNetworks = new[] { IpNetwork.Parse("192.168.1.20/24"), IpNetwork.Parse("fd00:1::20/64") };

        var v4Only = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], localNetworks, [],
            [IPAddress.Parse("8.8.8.8")], useExclusiveDns: false, hasIpV6: true);
        StringAssert.Contains(v4Only, "ip daddr { 192.168.1.0/24 } udp dport 53 dnat to 8.8.8.8\n");
        StringAssert.Contains(v4Only, "type filter hook forward priority 0;");
        StringAssert.Contains(v4Only, "ip6 daddr { fd00:1::/64 } udp dport 53 reject\n");
        StringAssert.Contains(v4Only, "ip6 daddr { fd00:1::/64 } tcp dport 53 reject with tcp reset\n");

        var v6Only = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], localNetworks, [],
            [IPAddress.Parse("2001:4860:4860::8888")], useExclusiveDns: false, hasIpV6: true);
        StringAssert.Contains(v6Only, "ip daddr { 192.168.1.0/24 } udp dport 53 reject\n");
        StringAssert.Contains(v6Only, "ip6 daddr { fd00:1::20 } return\n");
        StringAssert.Contains(v6Only, "ip6 daddr { fd00:1::/64 } udp dport 53 dnat to 2001:4860:4860::8888\n");
    }

    [TestMethod]
    public void DnsRedirectTakesAPersonsOwnDnsWhereDnsMustStayInTheVpn()
    {
        // a rootless container's lookup leaves by the person's own socket (podman's pasta or slirp4netns), past
        // prerouting and forward; root's and the system's users' never meet the rule, as the app's own lookups, nor do
        // this machine's own addresses, which the kernel sends by the loopback
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("VpnHoodClient", ["eth0"],
            [IpNetwork.Parse("192.168.1.20/24")], ["192.168.1.1"], [IPAddress.Parse("8.8.8.8")],
            useExclusiveDns: true, hasIpV6: true);

        StringAssert.Contains(ruleset,
            "  chain user {\n" +
            "    type nat hook output priority -100; policy accept;\n" +
            "    oifname \"lo\" return\n" +
            "    meta skuid >= 1000 ip daddr { 192.168.1.0/24 } udp dport 53 dnat to 8.8.8.8\n" +
            "    meta skuid >= 1000 ip daddr { 192.168.1.0/24 } tcp dport 53 dnat to 8.8.8.8\n" +
            "  }\n");

        // the query keeps the local network's source address, which the tunnel does not carry; the redirect's own
        // translation alone, from the address asked to the VPN's server
        StringAssert.Contains(ruleset,
            "  chain user_source {\n" +
            "    type nat hook postrouting priority 100; policy accept;\n" +
            "    oifname \"VpnHoodClient\" meta skuid >= 1000 ct status dnat ct original ip daddr { 192.168.1.0/24 } " +
            "ct original proto-dst 53 ct reply ip saddr 8.8.8.8 ct reply proto-src 53 masquerade\n");
    }

    // A NAT chain meets a flow's first packet alone: a flow conntrack tracked before the rule, as a firewall or Docker
    // has it track, kept its way to the local network's resolver, a container's forwarded one and the person's own.
    // It is refused, and a resolver's next query, from a new socket, redirected; the VPN's server is let through
    [TestMethod]
    public void DnsRedirectRefusesAFlowTrackedBeforeItWhereDnsMustStayInTheVpn()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"],
            [IpNetwork.Parse("192.168.1.20/24")], ["192.168.1.1"], [IPAddress.Parse("8.8.8.8")],
            useExclusiveDns: true, hasIpV6: true);

        StringAssert.Contains(ruleset,
            "  chain dns_tracked {\n" +
            "    type filter hook forward priority 0; policy accept;\n" +
            "    iifname { \"eth0\" } return\n" +
            "    ip daddr { 8.8.8.8 } return\n" +
            "    ip daddr { 192.168.1.0/24 } udp dport 53 reject\n" +
            "    ip daddr { 192.168.1.0/24 } tcp dport 53 reject with tcp reset\n" +
            "  }\n");

        StringAssert.Contains(ruleset,
            "  chain user_tracked {\n" +
            "    type filter hook output priority 0; policy accept;\n" +
            "    oifname \"lo\" return\n" +
            "    ip daddr { 8.8.8.8 } return\n" +
            "    meta skuid >= 1000 ip daddr { 192.168.1.0/24 } udp dport 53 reject\n" +
            "    meta skuid >= 1000 ip daddr { 192.168.1.0/24 } tcp dport 53 reject with tcp reset\n" +
            "  }\n");
    }

    // The VPN's server may lie in a network of the host's, as a VPN's 192.168.1.1 where the LAN is 192.168.1.0/24: a
    // NAT to its own address leaves no mark of a translation, so a lookup to it, the person's or a container's, would
    // be refused as a flow tracked before the rule
    [TestMethod]
    public void DnsRedirectLetsThroughTheVpnsServerInALocalNetwork()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], [IpNetwork.Parse("192.168.1.20/24")],
            [], [IPAddress.Parse("192.168.1.1"), IPAddress.Parse("192.168.1.2")], useExclusiveDns: true,
            hasIpV6: true);

        StringAssert.Contains(ruleset,
            "    ip daddr { 192.168.1.1, 192.168.1.2 } return\n" +
            "    ip daddr { 192.168.1.0/24 } udp dport 53 reject\n");

        StringAssert.Contains(ruleset,
            "    ip daddr { 192.168.1.1, 192.168.1.2 } return\n" +
            "    meta skuid >= 1000 ip daddr { 192.168.1.0/24 } udp dport 53 reject\n");
    }

    // A resolver at the local link's fe80:: address, as many a router advertises, is reached by a socket of this
    // machine, though by no forwarded packet. The person's own DNS to it is refused, never sent to the VPN's server: it
    // keeps its fe80:: source, which no answer through the tunnel reaches, and a socket connected to the link keeps it
    // there. This machine's own fe80:: address is told from the same address on another link by the loopback
    [TestMethod]
    public void DnsRedirectRefusesAPersonsOwnDnsToTheLinksResolver()
    {
        var localNetworks = new[] {
            IpNetwork.Parse("192.168.1.20/24"), IpNetwork.Parse("fd00:1::20/64"), IpNetwork.Parse("fe80::20/64")
        };

        var redirected = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], localNetworks, ["fe80::1%2"],
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888")], useExclusiveDns: true,
            hasIpV6: true);

        StringAssert.Contains(redirected,
            "    oifname \"lo\" return\n" +
            "    meta skuid >= 1000 ip6 daddr { fd00:1::/64 } udp dport 53 dnat to 2001:4860:4860::8888\n");

        StringAssert.Contains(redirected,
            "    ip6 daddr { 2001:4860:4860::8888 } return\n" +
            "    meta skuid >= 1000 ip6 daddr { fd00:1::/64, fe80::/64 } udp dport 53 reject\n");

        StringAssert.Contains(redirected, " ct original ip6 daddr { fd00:1::/64 } ct original proto-dst 53 ");
        Assert.DoesNotContain("fe80::20", redirected, "This machine's own fe80:: address stood for every link's.");

        // the forwarded chain is as it was: no fe80::
        StringAssert.Contains(redirected, "    ip6 daddr { fd00:1::/64 } udp dport 53 dnat to 2001:4860:4860::8888\n");

        // where the VPN has no IPv6 server, the person's own IPv6 DNS is refused, to the link's resolver too
        var refused = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], localNetworks, ["fe80::1%2"],
            [IPAddress.Parse("8.8.8.8")], useExclusiveDns: true, hasIpV6: true);

        StringAssert.Contains(refused,
            "  chain user {\n" +
            "    type filter hook output priority 0; policy accept;\n" +
            "    oifname \"lo\" return\n" +
            "    meta skuid >= 1000 ip6 daddr { fd00:1::/64, fe80::/64 } udp dport 53 reject\n");

        // with only the link's fe80:: network, the person's own DNS has a chain that refuses it, and the forwarded none
        var linkOnly = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"],
            [IpNetwork.Parse("192.168.1.20/24"), IpNetwork.Parse("fe80::20/64")], [],
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888")], useExclusiveDns: true,
            hasIpV6: true);

        StringAssert.Contains(linkOnly, "table ip6 vpnhood_dns_vh {\n  chain user_tracked {\n");
        StringAssert.Contains(linkOnly, "    meta skuid >= 1000 ip6 daddr { fe80::/64 } udp dport 53 reject\n");
    }

    [TestMethod]
    public void DnsRedirectRefusesAPersonsOwnDnsOfAFamilyTheVpnDnsDoesNotHave()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"],
            [IpNetwork.Parse("192.168.1.20/24"), IpNetwork.Parse("fd00:1::20/64")], [], [IPAddress.Parse("8.8.8.8")],
            useExclusiveDns: true, hasIpV6: true);

        StringAssert.Contains(ruleset, "  chain user {\n    type filter hook output priority 0; policy accept;\n" +
                                       "    oifname \"lo\" return\n");

        StringAssert.Contains(ruleset, "    meta skuid >= 1000 ip6 daddr { fd00:1::/64 } udp dport 53 reject\n");
        StringAssert.Contains(ruleset,
            "    meta skuid >= 1000 ip6 daddr { fd00:1::/64 } tcp dport 53 reject with tcp reset\n");

        Assert.AreEqual(1, ruleset.Split("masquerade").Length - 1, "the IPv4 table's alone");
    }

    [TestMethod]
    public void DnsRedirectLeavesThisMachinesOwnDnsWhereDnsMayBypassTheVpn()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], [IpNetwork.Parse("192.168.1.20/24")],
            ["192.168.1.1"], [IPAddress.Parse("8.8.8.8")], useExclusiveDns: false, hasIpV6: true);

        Assert.DoesNotContain("hook output", ruleset);
        Assert.DoesNotContain("masquerade", ruleset);

        // nor a container's flow that conntrack tracked before the rule, which may keep its way
        Assert.DoesNotContain("tracked", ruleset);
    }

    [TestMethod]
    public void DnsRedirectAlwaysClearsTheOldTables()
    {
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", [], [], [], [IPAddress.Parse("8.8.8.8")],
            useExclusiveDns: false, hasIpV6: true);

        Assert.AreEqual(
            "table ip vpnhood_dns_vh\ndelete table ip vpnhood_dns_vh\n" +
            "table ip6 vpnhood_dns_vh\ndelete table ip6 vpnhood_dns_vh\n", ruleset);
    }

    [TestMethod]
    public void DnsRedirectNamesNoIpV6TableOnASystemWithoutIpV6()
    {
        // a kernel without IPv6 may have no ip6 family in nftables, which would fail the whole load, also the
        // removal; such a system has no IPv6 DNS to keep in
        var localNetworks = new[] { IpNetwork.Parse("192.168.1.20/24"), IpNetwork.Parse("fd00:1::20/64") };
        var ruleset = LinuxTunVpnAdapter.CreateDnsRedirectRuleset("vh", ["eth0"], localNetworks, ["fd00:1::1"],
            [IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888")], useExclusiveDns: true,
            hasIpV6: false);

        StringAssert.Contains(ruleset, "ip daddr { 192.168.1.0/24 } udp dport 53 dnat to 8.8.8.8\n");
        StringAssert.Contains(ruleset, "meta skuid >= 1000 ip daddr { 192.168.1.0/24 } udp dport 53 dnat to 8.8.8.8\n");
        Assert.DoesNotContain("ip6", ruleset);
    }

    [TestMethod]
    public void ExistingAliasesRemainCompatible()
    {
        foreach (var appId in new[] { "com.vpnhood.client", "app:id/path_1-2", new string('a', 255) })
            Assert.AreEqual(appId, LinuxTunVpnAdapter.GetAdapterAlias(appId));
    }

    [TestMethod]
    [DataRow(256)]
    [DataRow(10000)]
    public void LongIdsHaveStableBoundedAliases(int length)
    {
        var appId = new string('a', length);
        var alias = LinuxTunVpnAdapter.GetAdapterAlias(appId);

        Assert.AreEqual(64 + 1 + 16, alias.Length);
        StringAssert.StartsWith(alias, new string('a', 64) + "-");
        Assert.AreEqual(alias, LinuxTunVpnAdapter.GetAdapterAlias(appId));
        Assert.AreNotEqual(alias, LinuxTunVpnAdapter.GetAdapterAlias(appId + "b"));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("app name\twith\nwhitespace")]
    [DataRow("应用程序/شبكة/🚀")]
    [DataRow("app'; $(echo unexpected) `echo unexpected` \" & | > < \\ \0")]
    public void ArbitraryIdsProduceNonemptyCommandSafeAliases(string appId)
    {
        var alias = LinuxTunVpnAdapter.GetAdapterAlias(appId);

        Assert.IsTrue(alias.Length is > 0 and <= 255);
        Assert.IsTrue(alias.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/'));
        Assert.AreEqual(alias, LinuxTunVpnAdapter.GetAdapterAlias(appId));
    }

    [TestMethod]
    public void SanitizingAnIdDoesNotDiscardItsIdentity()
    {
        Assert.AreNotEqual(LinuxTunVpnAdapter.GetAdapterAlias("app one"),
            LinuxTunVpnAdapter.GetAdapterAlias("app?one"));
    }

    [TestMethod]
    public void DerivedAliasesIdentifyOnlyUnheldLeftoversOfTheSameApp()
    {
        var appId = new string('a', 1000);
        var alias = LinuxTunVpnAdapter.GetAdapterAlias(appId);
        var own = new LinuxTunInfo("old-tun", alias, IsHeld: false, IsDown: false);
        var foreign = own with { Alias = LinuxTunVpnAdapter.GetAdapterAlias(appId + "other") };

        Assert.IsTrue(LinuxTunVpnAdapter.IsOwnLeftover(own, "new-tun", alias));
        Assert.IsTrue(LinuxTunVpnAdapter.IsOwnLeftover(own with { IsDown = true }, "new-tun", alias));
        Assert.IsFalse(LinuxTunVpnAdapter.IsOwnLeftover(own with { IsHeld = true }, "old-tun", alias));
        Assert.IsFalse(LinuxTunVpnAdapter.IsOwnLeftover(foreign, "old-tun", alias));
        Assert.IsFalse(LinuxTunVpnAdapter.IsOwnLeftover(foreign with { IsDown = true }, "old-tun", alias));
        Assert.IsFalse(LinuxTunVpnAdapter.IsOwnLeftover(own, "old-tun", null));
    }
}
