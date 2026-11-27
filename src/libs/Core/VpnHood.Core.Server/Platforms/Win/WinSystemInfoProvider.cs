using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Server.SystemInformation;
using VpnHood.Net.Toolkit.Logging;

// ReSharper disable MemberCanBePrivate.Local
// ReSharper disable StructCanBeMadeReadOnly

namespace VpnHood.Core.Server.Platforms.Win;

/// <summary>Reads a Windows machine's OS, memory and processors' use for the server, through the system's own
/// calls: its performance counters, which break on some machines, are not read.</summary>
[SupportedOSPlatform("windows")]
internal class WinSystemInfoProvider : ISystemInfoProvider
{
    private readonly Lock _cpuTimesLock = new();
    private WinCpuTimes _lastCpuTimes;
    private int? _lastCpuUsage;

    // a warning at a reading's first failure alone, as a call that fails would log one at every status
    private bool _hasMemoryFailed;
    private bool _hasCpuUsageFailed;

    // each reading on its own, and null where it fails, as 0 is a reading
    /// <inheritdoc/>
    public SystemInfo GetSystemInfo()
    {
        var memoryStatus = GetMemoryStatus();
        return new SystemInfo {
            OsInfo = GetOperatingSystemInfo(),
            // .NET's figure where the call fails, so the total is known whatever fails
            TotalMemory = memoryStatus != null
                ? (long)memoryStatus.Value.TotalPhys
                : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            AvailableMemory = memoryStatus != null ? (long)memoryStatus.Value.AvailPhys : null,
            CpuUsage = GetCpuUsage(),
            LogicalCoreCount = Environment.ProcessorCount
        };
    }

    /// <summary>Gets the OS's description, as .NET gives it, without the word Microsoft.</summary>
    public static string GetOperatingSystemInfo()
    {
        return RuntimeInformation.OSDescription.Replace("Microsoft", "").Trim();
    }

    private MemoryStatusEx? GetMemoryStatus()
    {
        var memoryStatus = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref memoryStatus))
            return memoryStatus;

        VhLogger.Instance.Log(_hasMemoryFailed ? LogLevel.Debug : LogLevel.Warning,
            new Win32Exception(Marshal.GetLastPInvokeError()), "Could not read the memory.");

        _hasMemoryFailed = true;
        return null;
    }

    private int? GetCpuUsage()
    {
        lock (_cpuTimesLock) {
            if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime)) {
                VhLogger.Instance.Log(_hasCpuUsageFailed ? LogLevel.Debug : LogLevel.Warning,
                    new Win32Exception(Marshal.GetLastPInvokeError()), "Could not read the processors' use.");

                _hasCpuUsageFailed = true;
                return null;
            }

            // from the zeros it starts with, the first reading is the use since the machine started
            var cpuTimes = new WinCpuTimes(idleTime, kernelTime, userTime);
            _lastCpuUsage = WinCpuTimes.GetCpuUsage(_lastCpuTimes, cpuTimes) ?? _lastCpuUsage;
            _lastCpuTimes = cpuTimes;
            return _lastCpuUsage;
        }
    }

    // MEMORYSTATUSEX, which GlobalMemoryStatusEx fills
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // each a FILETIME, in 100-nanosecond units, of all processors together
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);
}
