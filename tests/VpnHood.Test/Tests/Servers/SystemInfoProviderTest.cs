using VpnHood.Core.Server.Platforms.Linux;
using VpnHood.Core.Server.Platforms.Win;

namespace VpnHood.Test.Tests.Servers;

[TestClass]
public class SystemInfoProviderTest : TestBase
{
    // the server took the basic provider where its host gave none, which knows nothing of the memory or the
    // processors, so a server in a package's host reported them unknown
    [TestMethod]
    public async Task A_server_given_no_provider_reads_its_machine()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
            Assert.Inconclusive("Only .NET's figures are read on this OS.");

        using var accessManager = await TestHelper.CreateAccessManager();
        await using var server = await TestHelper.CreateServer(accessManager);

        Assert.IsGreaterThan(0, accessManager.LastServerInfo?.TotalMemory ?? 0);
        Assert.IsGreaterThan(0, accessManager.LastServerStatus?.AvailableMemory ?? 0);
        Assert.IsNotNull(accessManager.LastServerStatus?.CpuUsage);
    }

    // the kernel's kB is 1024 bytes, which the provider took as 1000, so a Linux server's memory read 2.3% low
    [TestMethod]
    public void Linux_memory_reads_a_kB_as_1024_bytes()
    {
        const string meminfo =
            "MemTotal:       16303520 kB\nMemFree:         1048576 kB\nMemAvailable:    8151760 kB\n";

        Assert.AreEqual(16303520L * 1024, LinuxSystemInfoProvider.ParseMemInfoValue(meminfo, "MemTotal"));
        Assert.AreEqual(8151760L * 1024, LinuxSystemInfoProvider.ParseMemInfoValue(meminfo, "MemAvailable"));
        Assert.IsNull(LinuxSystemInfoProvider.ParseMemInfoValue(meminfo, "SwapTotal"));
    }

    // the swap in use, from the kernel's own list, as BusyBox's swapon has no --show: its sizes in KiB, a space in a
    // name as \040
    [TestMethod]
    public void Linux_swap_reads_the_kernels_list_in_bytes()
    {
        const string procSwaps =
            "Filename\t\t\t\tType\t\tSize\t\tUsed\t\tPriority\n" +
            "/dev/sda3                               partition\t2097148\t\t1024\t\t-2\n" +
            "/opt/my\\040swap                          file\t\t1048572\t\t0\t\t-3\n";

        var swapFiles = LinuxOsConfigurationProvider.ParseProcSwaps(procSwaps);
        Assert.HasCount(2, swapFiles);
        Assert.AreEqual(new LinuxSwapFile("/dev/sda3", 2097148L * 1024, 1024L * 1024), swapFiles[0]);
        Assert.AreEqual(new LinuxSwapFile("/opt/my swap", 1048572L * 1024, 0), swapFiles[1]);
        Assert.IsEmpty(LinuxOsConfigurationProvider.ParseProcSwaps("Filename\tType\tSize\tUsed\tPriority\n"));
    }

    // the kernel's time holds the idle time: 100 units passed, 80 of the kernel's with 50 idle and 20 the user's
    [TestMethod]
    public void Windows_processor_use_takes_the_idle_time_out_of_the_kernels()
    {
        var start = new WinCpuTimes(Idle: 1000, Kernel: 3000, User: 2000);
        var end = new WinCpuTimes(Idle: 1050, Kernel: 3080, User: 2020);

        Assert.AreEqual(50, WinCpuTimes.GetCpuUsage(start, end));
        Assert.IsNull(WinCpuTimes.GetCpuUsage(end, end));
    }
}
