using VpnHood.AppHosting.Desktop.WindowsTun;

namespace VpnHood.AppUi.SmokeTest;

// The daemon's options an update's "service install" keeps from the command line the service has, as --remote-access an
// administrator gave a box with no screen; nothing from a line "service install" never wrote.
[TestClass]
public class WindowsServiceCommandLineTest
{
    [TestMethod]
    [DataRow("\"C:\\Program Files\\VpnHood CLIENT\\vhclient.exe\" daemon --remote-access", " --remote-access")]
    [DataRow("\"C:\\Program Files\\VpnHood CLIENT\\vhclient.exe\" daemon --remote-access  ", " --remote-access")]
    [DataRow("\"C:\\Program Files\\VpnHood CLIENT\\vhclient.exe\" daemon", "")]
    [DataRow(null, "")]
    public void An_update_keeps_the_daemons_options(string? commandLine, string options)
    {
        Assert.AreEqual(options, WindowsServiceSetup.GetDaemonOptions(commandLine));
    }

    [TestMethod]
    [DataRow("\"C:\\Program Files\\VpnHood CLIENT\\vhclient.exe\" daemonx --remote-access")]
    [DataRow("\"C:\\Program Files\\VpnHood CLIENT\\vhclient.exe\" ui --remote-access")]
    [DataRow("C:\\VpnHood\\vhclient.exe daemon --remote-access")]
    [DataRow("\"C:\\VpnHood\\vhclient.exe daemon --remote-access")]
    public void An_update_keeps_nothing_from_a_line_it_never_wrote(string commandLine)
    {
        Assert.AreEqual("", WindowsServiceSetup.GetDaemonOptions(commandLine));
    }
}
