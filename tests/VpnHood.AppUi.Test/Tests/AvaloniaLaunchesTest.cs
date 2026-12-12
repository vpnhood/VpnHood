using VpnHood.AppHosting.Avalonia.Desktop;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// A desktop run's launches (AvaloniaLaunches, AvaloniaDesktopHost): the run's own were one batch, and a second
// launch's went to the UI thread at once, so they ran between the batch's steps: a Quick Launch connected to the server
// chosen before an import's, and an import changed the chosen server during a Quick Launch's connect.
[TestClass]
public class AvaloniaLaunchesTest : UiTestBase
{
    [TestMethod]
    public Task A_quick_launch_given_during_an_import_waits_for_its_end()
    {
        return RunUi(async () => {
            var ui = new LaunchRecordingUi();
            var launches = new AvaloniaLaunches(ui);
            launches.ImportAccessKey("key");
            launches.QuickLaunch();

            await WaitStarted(ui, ["key"]);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
            CollectionAssert.AreEqual(new[] { "key" }, ui.Started.ToArray(), "the Quick Launch ran beside the import");

            ui.End("key");
            await WaitStarted(ui, ["key", LaunchRecordingUi.QuickLaunchName]);
            ui.End(LaunchRecordingUi.QuickLaunchName);
            await launches.Last;
        });
    }

    [TestMethod]
    public Task An_import_given_during_a_quick_launch_waits_for_its_end()
    {
        return RunUi(async () => {
            var ui = new LaunchRecordingUi();
            var launches = new AvaloniaLaunches(ui);
            launches.QuickLaunch();
            launches.ImportAccessKey("key");

            await WaitStarted(ui, [LaunchRecordingUi.QuickLaunchName]);
            await Task.Delay(TimeSpan.FromMilliseconds(200), TestCt);
            CollectionAssert.AreEqual(new[] { LaunchRecordingUi.QuickLaunchName }, ui.Started.ToArray(),
                "the import ran beside the Quick Launch");

            ui.End(LaunchRecordingUi.QuickLaunchName);
            await WaitStarted(ui, [LaunchRecordingUi.QuickLaunchName, "key"]);
            ui.End("key");
            await launches.Last;
        });
    }

    [TestMethod]
    public Task A_launch_that_fails_lets_the_next_one_run()
    {
        return RunUi(async () => {
            var ui = new LaunchRecordingUi();
            var launches = new AvaloniaLaunches(ui);
            launches.ImportAccessKey("fails");
            launches.QuickLaunch();

            await WaitStarted(ui, [LaunchRecordingUi.QuickLaunchName]);
            ui.End(LaunchRecordingUi.QuickLaunchName);
            await launches.Last;
        });
    }

    private Task WaitStarted(LaunchRecordingUi ui, IReadOnlyList<string> launches)
    {
        return AssertEqualsWait(string.Join(", ", launches), () => string.Join(", ", ui.Started));
    }
}
