namespace VpnHood.Core.Server.Platforms.Win;

// the processors' times GetSystemTimes gives, in 100-nanosecond units, of all processors together; the kernel's time
// holds the idle time
internal readonly record struct WinCpuTimes(long Idle, long Kernel, long User)
{
    // the processors' use between two readings, in percent, or null where no time passed between them
    public static int? GetCpuUsage(WinCpuTimes previous, WinCpuTimes current)
    {
        var total = current.Kernel - previous.Kernel + (current.User - previous.User);
        if (total <= 0)
            return null;

        var busy = total - (current.Idle - previous.Idle);
        return (int)Math.Clamp(100.0 * busy / total, 0, 100);
    }
}
