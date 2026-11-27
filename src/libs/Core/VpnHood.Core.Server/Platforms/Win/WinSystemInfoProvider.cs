using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Server.SystemInformation;
using VpnHood.Net.Toolkit.Logging;

#pragma warning disable CA1416

// ReSharper disable MemberCanBePrivate.Local
// ReSharper disable StructCanBeMadeReadOnly

namespace VpnHood.Core.Server.Platforms.Win;

/// <summary>Reads a Windows machine's OS, memory and processors' use for the server, from its performance
/// counters.</summary>
public class WinSystemInfoProvider : ISystemInfoProvider
{
    // made at the first reading, not with the provider: on a machine whose counters are broken the server still starts
    private readonly Lock _cpuCounterLock = new();
    private PerformanceCounter? _cpuCounter;

    // a warning at a reading's first failure alone, as broken counters would log one at every status
    private bool _hasAvailableMemoryFailed;
    private bool _hasCpuUsageFailed;

    // each reading on its own, and null where it fails, as 0 is a reading
    /// <inheritdoc/>
    public SystemInfo GetSystemInfo()
    {
        return new SystemInfo {
            OsInfo = GetOperatingSystemInfo(),
            TotalMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
            AvailableMemory = GetAvailableMemory(),
            CpuUsage = GetCpuUsage(),
            LogicalCoreCount = Environment.ProcessorCount
        };
    }

    /// <summary>Gets the OS's description, as .NET gives it, without the word Microsoft.</summary>
    public static string GetOperatingSystemInfo()
    {
        return RuntimeInformation.OSDescription.Replace("Microsoft", "").Trim();
    }

    private long? GetAvailableMemory()
    {
        try {
            using var availableMemoryCounter = new PerformanceCounter("Memory", "Available Bytes");
            return availableMemoryCounter.RawValue;
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(_hasAvailableMemoryFailed ? LogLevel.Debug : LogLevel.Warning, ex,
                "Could not read the available memory.");
            _hasAvailableMemoryFailed = true;
            return null;
        }
    }

    private int? GetCpuUsage()
    {
        try {
            lock (_cpuCounterLock) {
                _cpuCounter ??= new PerformanceCounter("Processor", "% Processor Time", "_Total");
                return (int)_cpuCounter.NextValue();
            }
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(_hasCpuUsageFailed ? LogLevel.Debug : LogLevel.Warning, ex,
                "Could not read the processors' use.");
            _hasCpuUsageFailed = true;
            return null;
        }
    }
}