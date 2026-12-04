using VpnHood.Core.Client.Devices.Linux;

namespace VpnHood.AppLogic.Test.Tests;

// The VPN host's command line, which the daemon writes and the VPN host reads: a gateway's flag rides on it.
[TestClass]
public class LinuxVpnHostArgsTest
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void The_vpn_host_reads_back_what_the_daemon_writes(bool isGateway)
    {
        var written = new LinuxVpnHostArgs { StorageFolder = "/opt/vpnhood-client/storage", IsGateway = isGateway };

        var read = LinuxVpnHostArgs.TryParse(written.ToArgs()) ??
                   throw new AssertFailedException("The VPN host refused the daemon's own command line.");

        Assert.AreEqual(written.StorageFolder, read.StorageFolder);
        Assert.AreEqual(isGateway, read.IsGateway);
    }

    // anything the daemon never writes is refused, so a mistyped one fails at once rather than as a folder named after
    // an option or a gateway's flag lost
    [TestMethod]
    [DataRow(new string[] { })]
    [DataRow(new[] { "--storage" })]
    [DataRow(new[] { "--storage", " " })]
    [DataRow(new[] { "--storage", "--gateway" })]
    [DataRow(new[] { "--gateway", "--storage", "/opt/vpnhood-client/storage" })]
    [DataRow(new[] { "--storage", "/opt/vpnhood-client/storage", "--other" })]
    [DataRow(new[] { "--storage", "/opt/vpnhood-client/storage", "--gateway", "--gateway" })]
    public void The_vpn_host_refuses_a_command_line_the_daemon_never_writes(string[] args)
    {
        Assert.IsNull(LinuxVpnHostArgs.TryParse(args));
    }
}
