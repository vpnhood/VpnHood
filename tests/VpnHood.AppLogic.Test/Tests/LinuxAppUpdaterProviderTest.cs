using VpnHood.AppHosting.Desktop.Linux;

namespace VpnHood.AppLogic.Test.Tests;

// The Linux updater's run of the installer, in a unit of its own: a signal that ends systemd-run while the unit runs on
// is the install stopping this service, and any other end, as systemd's own status for a unit it could not start, says
// the install failed. Only a signal's code asks systemd whether the unit runs on.
[TestClass]
public class LinuxAppUpdaterProviderTest
{
    [TestMethod]
    public void A_signals_code_asks_whether_the_unit_runs_on()
    {
        Assert.IsTrue(LinuxAppUpdaterProvider.IsEndedBySignal(128 + 15), "SIGTERM");
        Assert.IsTrue(LinuxAppUpdaterProvider.IsEndedBySignal(128 + 9), "SIGKILL");
    }

    [TestMethod]
    public void A_code_of_the_units_own_is_a_failure_with_no_more_asked()
    {
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(203), "systemd's EXEC");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(200), "systemd's CHDIR");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(255), "systemd-run's own failure");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(1), "the updater's own failure");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(0), "an update with nothing to install");
    }
}
