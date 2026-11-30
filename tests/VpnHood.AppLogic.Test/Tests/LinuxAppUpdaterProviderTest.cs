using VpnHood.AppHosting.Desktop.Linux;

namespace VpnHood.AppLogic.Test.Tests;

// The Linux updater's run of the installer, in a unit of its own: a signal that ends systemd-run is the install stopping
// this service, and any other end, as systemd's own status for a unit it could not start, says the install failed.
[TestClass]
public class LinuxAppUpdaterProviderTest
{
    [TestMethod]
    public void A_signal_is_the_service_stopping()
    {
        Assert.IsTrue(LinuxAppUpdaterProvider.IsEndedBySignal(128 + 15), "SIGTERM");
        Assert.IsTrue(LinuxAppUpdaterProvider.IsEndedBySignal(128 + 9), "SIGKILL");
    }

    [TestMethod]
    public void A_unit_that_could_not_start_is_a_failure()
    {
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(203), "systemd's EXEC");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(200), "systemd's CHDIR");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(255), "systemd-run's own failure");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(1), "the updater's own failure");
        Assert.IsFalse(LinuxAppUpdaterProvider.IsEndedBySignal(0), "an update with nothing to install");
    }
}
