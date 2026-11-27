using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Server.SystemInformation;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Server.Platforms.Linux;

/// <summary>Reads a Linux machine's OS, memory and processors' use for the server, from <c>/proc</c> and
/// <c>/etc/os-release</c>.</summary>
internal class LinuxSystemInfoProvider : ISystemInfoProvider
{
    private static long? GetMemInfoValue(string key)
    {
        try {
            return ParseMemInfoValue(File.ReadAllText("/proc/meminfo"), key);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not read {Key} from /proc/meminfo.", key);
            return null;
        }
    }

    // a line such as "MemTotal:       16303520 kB", whose kB is the kernel's 1024 bytes
    internal static long? ParseMemInfoValue(string meminfo, string key)
    {
        var line = meminfo.Split('\n').FirstOrDefault(x => x.StartsWith($"{key}:", StringComparison.Ordinal));
        var tokens = line?.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens is not { Length: >= 2 })
            return null;

        return long.Parse(tokens[1], CultureInfo.InvariantCulture) * 1024;
    }

    private long _lastCpuTotalTime;
    private long _lastCpuIdleTime;
    private int _lastUsage;

    private int? GetCpuUsage()
    {
        try {
            // Read the first line of the /proc/stat file
            var statLine = File.ReadAllLines("/proc/stat")[0];

            // Split the line into fields
            var fields = statLine
                .Split(' ')
                .Where(x => x.Trim() != "").ToArray();

            // Parse the fields
            var userTime = long.Parse(fields[1]);
            var niceTime = long.Parse(fields[2]);
            var systemTime = long.Parse(fields[3]);
            var idleTime = long.Parse(fields[4]);
            var ioWaitTime = long.Parse(fields[5]);
            var irqTime = long.Parse(fields[6]);
            var softIrqTime = long.Parse(fields[7]);

            // Calculate the total CPU time
            var totalTime = userTime + niceTime + systemTime + idleTime + ioWaitTime + irqTime + softIrqTime;

            // Calculate the CPU usage
            var lapIdleTime = idleTime - _lastCpuIdleTime;
            var lapTotalTime = totalTime - _lastCpuTotalTime;
            if (lapTotalTime == 0)
                return _lastUsage;

            var usage = 100.0 * (lapTotalTime - lapIdleTime) / lapTotalTime;

            _lastCpuIdleTime = idleTime;
            _lastCpuTotalTime = totalTime;
            _lastUsage = (int)usage;
            return (int)usage;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not read CPU usage from /proc/stat.");
            return null;
        }
    }

    /// <inheritdoc/>
    public SystemInfo GetSystemInfo()
    {
        return new SystemInfo {
            OsInfo = GetOperatingSystemInfo(),
            TotalMemory = GetMemInfoValue("MemTotal"),
            AvailableMemory = GetMemInfoValue("MemAvailable"),
            CpuUsage = GetCpuUsage(),
            LogicalCoreCount = Environment.ProcessorCount
        };
    }

    /// <summary>Gets the OS's name from <c>/etc/os-release</c>, or Linux where it gives none, with the machine's
    /// architecture.</summary>
    public string GetOperatingSystemInfo()
    {
        // os-release may hold comments without '=' (Tumbleweed's do) and blank lines
        var prettyName = File.Exists("/etc/os-release")
            ? File
                .ReadAllLines("/etc/os-release")
                .Select(line => line.Split('=', 2))
                .Where(split => split is ["PRETTY_NAME", _])
                .Select(split => split[1].Replace("\"", "").Trim())
                .FirstOrDefault()
            : null;

        if (string.IsNullOrEmpty(prettyName)) prettyName = "Linux";
        prettyName += $", {RuntimeInformation.OSArchitecture}";
        return prettyName.Trim();
    }
}