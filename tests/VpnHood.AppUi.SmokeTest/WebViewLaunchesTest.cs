using VpnHood.AppHosting.WebView.Windows;

namespace VpnHood.AppUi.SmokeTest;

// The web view UI's launches (WebViewLaunches, WindowsWebViewUi): the run published the app to a second launch before
// its own imports were done, so a second launch's Quick Launch connected to the server chosen before the run's import,
// and an import changed the chosen server during the run's Quick Launch.
[TestClass]
public class WebViewLaunchesTest
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestMethod]
    public async Task A_quick_launch_given_during_an_import_waits_for_its_end()
    {
        var recorder = new LaunchRecorder();
        var launches = new WebViewLaunches(LaunchRecordingApi.Create(recorder));
        var import = launches.ImportAccessKey("vh:key", TestCt);
        var quickLaunch = launches.QuickLaunch(TestCt);

        await WaitStarted(recorder, ["import vh:key"]);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
        CollectionAssert.AreEqual(new[] { "import vh:key" }, recorder.Started.ToArray(),
            "the Quick Launch ran beside the import");

        recorder.End("import vh:key");
        await import.WaitAsync(Wait, TestCt);
        await WaitStarted(recorder, ["import vh:key", LaunchRecordingApi.QuickLaunchName]);
        recorder.End(LaunchRecordingApi.QuickLaunchName);
        await quickLaunch.WaitAsync(Wait, TestCt);
    }

    [TestMethod]
    public async Task An_import_given_during_a_quick_launch_waits_for_its_end()
    {
        var recorder = new LaunchRecorder();
        var launches = new WebViewLaunches(LaunchRecordingApi.Create(recorder));
        var quickLaunch = launches.QuickLaunch(TestCt);
        var import = launches.ImportAccessKey("vh:key", TestCt);

        await WaitStarted(recorder, [LaunchRecordingApi.QuickLaunchName]);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
        CollectionAssert.AreEqual(new[] { LaunchRecordingApi.QuickLaunchName }, recorder.Started.ToArray(),
            "the import ran beside the Quick Launch");

        recorder.End(LaunchRecordingApi.QuickLaunchName);
        await quickLaunch.WaitAsync(Wait, TestCt);
        await WaitStarted(recorder, [LaunchRecordingApi.QuickLaunchName, "import vh:key"]);
        recorder.End("import vh:key");
        await import.WaitAsync(Wait, TestCt);
    }

    // a second launch that gives up while its import waits its turn is told at once, and the launch after it still
    // waits for the one before
    [TestMethod]
    public async Task A_launch_given_up_while_it_waits_ends_at_once_and_keeps_the_order()
    {
        var recorder = new LaunchRecorder();
        var launches = new WebViewLaunches(LaunchRecordingApi.Create(recorder));
        var quickLaunch = launches.QuickLaunch(TestCt);
        using var giveUp = new CancellationTokenSource();
        var givenUpImport = launches.ImportAccessKey("vh:given-up", giveUp.Token);
        var nextImport = launches.ImportAccessKey("vh:next", TestCt);
        await WaitStarted(recorder, [LaunchRecordingApi.QuickLaunchName]);

        await giveUp.CancelAsync();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => givenUpImport.WaitAsync(Wait, TestCt));
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
        CollectionAssert.AreEqual(new[] { LaunchRecordingApi.QuickLaunchName }, recorder.Started.ToArray(),
            "the next import ran beside the Quick Launch");

        recorder.End(LaunchRecordingApi.QuickLaunchName);
        await quickLaunch.WaitAsync(Wait, TestCt);
        await WaitStarted(recorder, [LaunchRecordingApi.QuickLaunchName, "import vh:next"]);
        recorder.End("import vh:next");
        await nextImport.WaitAsync(Wait, TestCt);
    }

    private async Task WaitStarted(LaunchRecorder recorder, IReadOnlyList<string> launches)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!recorder.Started.SequenceEqual(launches) && DateTime.UtcNow < deadline)
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestCt);

        CollectionAssert.AreEqual(launches.ToArray(), recorder.Started.ToArray());
    }
}
