using System.Diagnostics;
using VpnHood.Test;

namespace VpnHood.AppLogic.Test.Tests;

// The Windows install's updater, vhupdate.ps1 (pub/lib/vh-installer/win/install-client-updater.ps1), as the service
// runs it: its last line on the console is why it installed nothing, which the service shows, as update.log, which the
// task's runs share, may hold another run's.
[TestClass]
public class WindowsUpdaterScriptTest
{
    public required TestContext TestContext { get; set; }

    // A failure before the updater takes its mutex, as an install whose publish.json cannot be read, is this run's last
    // word on the console, which the service reads, where the run wrote nothing; the shared log, which another run may
    // hold, it leaves alone.
    [TestMethod]
    public async Task A_failure_before_the_mutex_is_the_runs_last_word()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows PowerShell runs the updater.");

        // an install with the updater and an earlier run's log, but no current\publish.json
        var installPath = Path.Combine(TestHelper.AssemblyWorkingPath, $"win-updater-{Guid.NewGuid():N}");
        Directory.CreateDirectory(installPath);
        var scriptPath = Path.Combine(installPath, "vhupdate.ps1");
        File.Copy(FindScript(), scriptPath);
        var logPath = Path.Combine(installPath, "update.log");
        await File.WriteAllTextAsync(logPath, "Installed 1.0.0.\r\n", TestContext.CancellationToken);

        var startInfo = new ProcessStartInfo {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath })
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not run PowerShell.");
        var outputTask = process.StandardOutput.ReadToEndAsync(TestContext.CancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(TestContext.CancellationToken);
        await process.WaitForExitAsync(TestContext.CancellationToken);
        var output = await outputTask;
        await errorTask;

        Assert.AreEqual(1, process.ExitCode);
        var lastOutputLine = output.Split('\n').LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();
        Assert.IsNotNull(lastOutputLine, "The run said nothing on the console of why it failed.");
        Assert.StartsWith("The update failed:", lastOutputLine);
        Assert.AreEqual("Installed 1.0.0.\r\n", await File.ReadAllTextAsync(logPath, TestContext.CancellationToken));
    }

    // the repository's copy, from the test's build folder up
    private static string FindScript()
    {
        const string relativePath = @"pub\lib\vh-installer\win\install-client-updater.ps1";
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent) {
            var path = Path.Combine(folder.FullName, relativePath);
            if (File.Exists(path))
                return path;
        }

        throw new FileNotFoundException("The repository's updater script is not above the test's build folder.",
            relativePath);
    }
}
