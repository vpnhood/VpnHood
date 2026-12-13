using System.Diagnostics;
using System.IO;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppUi.SmokeTest;

// The tests' headless Edge left helper processes behind, which held its profile folder after the run: its processes
// end with it, after a test that passed and after a start that was canceled, and an Edge of another's is left alone.
// The folder's delete is HeadlessEdge's own, told where it fails: a file of a just-ended Edge's profile can stay in use
// a moment by a process outside its job, as a virus scanner's
[TestClass]
[TestCategory(UiPageWalkTest.Category)]
public class HeadlessEdgeTest
{
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;


    [TestMethod]
    [DoNotParallelize] // it counts every headless Edge of the tests
    public async Task No_Edge_process_of_the_tests_outlives_a_run_or_a_canceled_start()
    {
        var edgePath = HeadlessEdge.FindExecutable()
                       ?? throw new AssertInconclusiveException("Microsoft Edge is not installed.");

        // An Edge of another's, apart from the tests' own: in a job and a profile of its own, so the test ends it by
        // its job, never by a process id another process may have taken by then, and whatever ended the test
        var otherProfile = Path.Combine(Path.GetTempPath(), $"VpnHood.UiSmokeTest.OtherEdge.{Guid.CreateVersion7():N}");
        using var otherEdge = JobProcess.Start(edgePath, [
            "--headless=new", $"--user-data-dir={otherProfile}", "--no-first-run", "--no-default-browser-check",
            "--do-not-de-elevate", "about:blank"
        ]);

        try {
            // the look itself finds a running Edge: the other's, by the same query
            await VhTestUtil.AssertEqualsWait(true, async () => (await GetEdgeProcessIds(otherProfile)).Count > 0,
                "The look found no Edge, the other's either.", cancellationToken: TestCt);

            await RunEdge(edgePath);
            await AssertNoneLeft("after a run that passed");

            // a start canceled as Edge comes up
            using var canceled = new CancellationTokenSource();
            await canceled.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                HeadlessEdge.StartAsync(edgePath, new Uri("about:blank"), canceled.Token));

            await AssertNoneLeft("after a canceled start");
            Assert.IsTrue(otherEdge.IsRunning, "Another's Edge was ended.");
        }
        finally {
            await EndOtherEdge(otherEdge, otherProfile);
        }
    }

    // the other Edge's end, its profile's removal tried: a failure is told, as a virus scanner may hold a file of a
    // just-ended Edge's a moment
    private static async Task EndOtherEdge(JobProcess otherEdge, string otherProfile)
    {
        if (!await otherEdge.TerminateAll(TimeSpan.FromSeconds(10)))
            Console.WriteLine("The other Edge, or a helper of its, may still be running.");

        try {
            if (Directory.Exists(otherProfile))
                Directory.Delete(otherProfile, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            Console.WriteLine($"The other Edge's profile folder is left behind: {otherProfile}. {ex.Message}");
        }
    }

    // a run that passes, its page read once, then closed twice, as by its owner and by the using after: the second
    // close read the closed process's id, and threw
    private async Task RunEdge(string edgePath)
    {
        await using var edge = await HeadlessEdge.StartAsync(edgePath, new Uri("about:blank"), TestCt);
        Assert.AreEqual(2, (await edge.EvaluateAsync("1 + 1", TestCt)).GetInt32());
        // ReSharper disable once DisposeOnUsingVariable
        await edge.DisposeAsync();
    }

    // no Edge of this run's tests left running
    private async Task AssertNoneLeft(string when)
    {
        Assert.IsEmpty(await GetEdgeProcessIds(HeadlessEdge.RunProfilePrefix),
            $"An Edge process of the tests is left {when}.");
    }

    // The Edge processes whose command line names the profile given, as Windows lists them. A look that fails throws:
    // an empty list from a failed query would pass for none left
    private async Task<IReadOnlyList<int>> GetEdgeProcessIds(string profile)
    {
        using var powerShell = Process.Start(new ProcessStartInfo("powershell.exe") {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = {
                "-NoProfile", "-Command",
                "$ErrorActionPreference = 'Stop'; " +
                "Get-CimInstance Win32_Process -Filter \"Name='msedge.exe'\" | " +
                $"Where-Object {{ $_.CommandLine -like '*{profile}*' }} | ForEach-Object {{ $_.ProcessId }}"
            }
        }) ?? throw new InvalidOperationException("PowerShell did not start.");

        var output = powerShell.StandardOutput.ReadToEndAsync(TestCt);
        var error = await powerShell.StandardError.ReadToEndAsync(TestCt);
        await powerShell.WaitForExitAsync(TestCt);
        if (powerShell.ExitCode != 0 || !string.IsNullOrWhiteSpace(error))
            throw new InvalidOperationException($"The look for Edge processes failed. {error}");

        return (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(int.Parse)
            .ToArray();
    }
}
