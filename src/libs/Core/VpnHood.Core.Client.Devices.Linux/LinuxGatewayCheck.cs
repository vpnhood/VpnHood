using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.Devices.Linux;

/// <summary>
/// A gateway's check before each connect, where its system has one: a <c>vpnhood-gateway</c> on the service's
/// <c>PATH</c>, as the OpenWrt packages put beside their <c>resolvconf</c>. Its <c>check</c> prints what keeps the
/// network from the tunnel, such as firewall flow offloading, which goes around the kill switch, or nothing; a system
/// without one has nothing to check.
/// </summary>
internal static class LinuxGatewayCheck
{
    /// <summary>The check's name on <c>PATH</c>.</summary>
    public const string ToolName = "vpnhood-gateway";

    // a router's firewall and dnsmasq settings are read in a moment; longer is a check that hangs
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Runs the system's check, if it has one.</summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="InvalidOperationException">The check found a problem, which is the message.</exception>
    /// <exception cref="System.Runtime.InteropServices.ExternalException">The check itself failed.</exception>
    /// <exception cref="TimeoutException">The check did not end in time.</exception>
    public static async Task Run(CancellationToken cancellationToken)
    {
        var toolPath = FindOnPath(Environment.GetEnvironmentVariable("PATH"));
        if (toolPath == null)
            return;

        // its problems are its output: an exit code other than 0 is the check that broke, never a problem it found
        var problems = (await OsUtils.ExecuteCommandAsync(toolPath, "check", Timeout, cancellationToken).Vhc()).Trim();
        if (problems.Length > 0)
            throw new InvalidOperationException(problems);
    }

    /// <summary>Finds the check in a <c>PATH</c>'s folders, the first that has it as a program, as a shell would.</summary>
    /// <param name="path">The folders, separated by colons, as <c>PATH</c> has them.</param>
    /// <returns>The check's path, or <see langword="null"/> where no folder has it.</returns>
    internal static string? FindOnPath(string? path)
    {
        return (path ?? string.Empty)
            .Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathRooted) // a relative folder is the caller's current one, never the system's
            .Select(folder => Path.Combine(folder, ToolName))
            .FirstOrDefault(IsProgram);
    }

    // a file that may run: one without an execute bit never shadows the real check in a later folder
    private static bool IsProgram(string filePath)
    {
        const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return !OperatingSystem.IsWindows() && File.Exists(filePath) &&
               (File.GetUnixFileMode(filePath) & executable) != 0;
    }
}
